// Package subscriptionkey holds each app's APIM subscription key, which the proxy adds to the app's requests so
// that APIM counts quotas per app.
//
// Each key is a Secret in the proxy's own namespace, named after the app's Helm release. The app chart writes it.
// The proxy can read only the Secrets in its own namespace, never the apps' Secrets.
package subscriptionkey

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"time"

	"golang.org/x/net/http/httpguts"
	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/client-go/informers"
	"k8s.io/client-go/kubernetes"
	"k8s.io/client-go/tools/cache"

	"altinn.studio/common/domain/app"
)

const (
	// DataKey is the key in the Secret's data that holds the subscription key.
	DataKey = "apim-subscription-key"
	// resyncPeriod is 0: the informer's watch keeps the cache current.
	resyncPeriod = 0
)

var (
	// ErrNoSecret means the app has no Secret with a subscription key.
	ErrNoSecret = errors.New("no subscription key Secret")
	// ErrNotLoaded means the proxy hasn't listed the Secrets yet, so it doesn't know whether the app has one.
	ErrNotLoaded = errors.New("the subscription key Secrets are not loaded yet")
	// ErrInvalid means the app's Secret has no subscription key that can go in a header.
	ErrInvalid = errors.New("the subscription key Secret has no valid " + DataKey)
)

// Keys holds the subscription keys in the proxy's namespace.
type Keys struct {
	informer  cache.SharedIndexInformer
	namespace string
}

// New returns Keys that watches the Secrets in namespace through client. Call Run to start watching.
func New(client kubernetes.Interface, namespace string) (*Keys, error) {
	factory := informers.NewSharedInformerFactoryWithOptions(
		client,
		resyncPeriod,
		informers.WithNamespace(namespace),
	)
	informer := factory.Core().V1().Secrets().Informer()
	if err := informer.SetTransform(slimSecret); err != nil {
		return nil, fmt.Errorf("set the Secret transform: %w", err)
	}
	return &Keys{informer: informer, namespace: namespace}, nil
}

// Run watches the Secrets until ctx is done.
func (k *Keys) Run(ctx context.Context) {
	k.informer.Run(ctx.Done())
}

// Synced reports whether the proxy has listed the Secrets once.
func (k *Keys) Synced() bool {
	return k.informer.HasSynced()
}

// WaitForSync waits until the proxy has listed the Secrets, or ctx is done or timeout passes.
func (k *Keys) WaitForSync(ctx context.Context, timeout time.Duration) bool {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	return cache.WaitForCacheSync(ctx.Done(), k.informer.HasSynced)
}

// Key returns the subscription key of id, from the Secret named after its Helm release, such as ttd-my-app. It
// returns ErrNoSecret when the app has no Secret, ErrInvalid when its Secret holds no key that can go in a
// header, and ErrNotLoaded before the proxy has listed the Secrets.
func (k *Keys) Key(id app.ID) (string, error) {
	if !k.informer.HasSynced() {
		return "", ErrNotLoaded
	}
	object, exists, err := k.informer.GetStore().GetByKey(k.namespace + "/" + id.Release())
	if err != nil || !exists {
		return "", ErrNoSecret
	}
	secret, ok := object.(*corev1.Secret)
	if !ok {
		return "", ErrNoSecret
	}
	key, ok := Parse(secret.Data[DataKey])
	if !ok {
		return "", ErrInvalid
	}
	return key, nil
}

// Parse returns the subscription key in value, the Secret's data. Surrounding whitespace, such as the newline
// a file often ends with, is not part of it.
func Parse(value []byte) (string, bool) {
	key := strings.TrimSpace(string(value))
	if key == "" || !httpguts.ValidHeaderFieldValue(key) {
		return "", false
	}
	return key, true
}

// slimSecret keeps a Secret's name and subscription key. Anything else, such as a DeletedFinalStateUnknown,
// passes unchanged.
func slimSecret(object any) (any, error) {
	secret, ok := object.(*corev1.Secret)
	if !ok {
		return object, nil
	}
	slim := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{
			Name:            secret.Name,
			Namespace:       secret.Namespace,
			UID:             secret.UID,
			ResourceVersion: secret.ResourceVersion,
		},
	}
	if key, ok := secret.Data[DataKey]; ok {
		slim.Data = map[string][]byte{DataKey: key}
	}
	return slim, nil
}
