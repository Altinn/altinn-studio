// Package identity tells which app sent a request, from the caller's identity in the Linkerd service mesh.
//
// Linkerd's proxy in front of the platform proxy sets l5d-client-id to the client's mTLS identity,
// <service account>.<namespace>.serviceaccount.identity.linkerd.cluster.local, and removes any value the client
// sent when the connection has no mTLS identity. It only does so for connections it handles as HTTP, so the
// platform proxy's Linkerd policy refuses every connection that is not HTTP.
//
// The app chart gives each app a service account of its own, named after the app's Helm release, <org>-<app>. The
// caller is the app whose release created its service account. Any other account, such as default or one an app
// names in serviceAccountName, is not an app's.
//
// An app can still borrow another app's account, by naming it in serviceAccountName. That gets it nothing it can't
// already get: anyone who can run a pod in the apps' namespace can mount the accesstoken certificate the proxy
// signs with, and sign a token for any app.
package identity

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"time"

	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/client-go/informers"
	"k8s.io/client-go/kubernetes"
	"k8s.io/client-go/tools/cache"

	"altinn.studio/common/app"
	"altinn.studio/common/serviceowner"
)

const (
	// ClientIDHeader is the header Linkerd's inbound proxy sets to the client's mTLS identity.
	ClientIDHeader = "l5d-client-id"
	// AppsNamespace is the namespace apps run in. Only callers there are apps.
	AppsNamespace = "default"
	// identitySuffix follows the service account and namespace in a Linkerd identity, in the runtime clusters'
	// trust domain, cluster.local.
	identitySuffix = ".serviceaccount.identity.linkerd.cluster.local"
	// releaseAnnotation is the Helm release that manages a resource.
	releaseAnnotation = "meta.helm.sh/release-name"
	// releaseLabel is the release the app chart labels its resources with.
	releaseLabel = "release"
	// chartName is the app chart's name. The chart names an app's service account <release>-<chartName>.
	chartName = "deployment"
	// maxNameLength is where Helm charts cut names, the length of a DNS label.
	maxNameLength = 63
	// resyncPeriod is 0: the informer's watch keeps the cache current, and lookups need no periodic events.
	resyncPeriod = 0
)

// Outcome is whether the proxy identified the caller, or why not. Its values are bounded, so it goes on metrics.
type Outcome string

const (
	// Identified means the caller runs as the service account the app chart created for one of the service
	// owner's apps.
	Identified Outcome = "identified"
	// NoIdentity means the request had no Linkerd identity, or one the proxy cannot read.
	NoIdentity Outcome = "no_identity"
	// OtherNamespace means the caller does not run in the apps' namespace.
	OtherNamespace Outcome = "other_namespace"
	// UnknownServiceAccount means the proxy knows of no service account by the caller's name.
	UnknownServiceAccount Outcome = "unknown_service_account"
	// NotAnApp means the caller's service account is not one the app chart created for one of the service
	// owner's apps.
	NotAnApp Outcome = "not_an_app"
)

// Caller is who sent a request.
type Caller struct {
	// App is the app, when the caller is identified.
	App     app.ID
	Outcome Outcome
	// ServiceAccount is the service account the caller runs as, when its identity is in the apps' namespace.
	ServiceAccount string
}

var errNotAnIdentity = errors.New("not a Linkerd service account identity")

// ParseClientID returns the service account and namespace in a Linkerd identity, such as
// my-sa.default.serviceaccount.identity.linkerd.cluster.local. A service account's name may contain dots, and a
// namespace's may not, so the namespace is the last label before the suffix.
func ParseClientID(clientID string) (serviceAccount, namespace string, err error) {
	rest, ok := strings.CutSuffix(clientID, identitySuffix)
	if !ok {
		return "", "", errNotAnIdentity
	}
	dot := strings.LastIndexByte(rest, '.')
	if dot <= 0 || dot == len(rest)-1 {
		return "", "", errNotAnIdentity
	}
	return rest[:dot], rest[dot+1:], nil
}

// Apps identifies callers from the service accounts in the apps' namespace.
type Apps struct {
	serviceAccounts cache.SharedIndexInformer
	serviceOwner    serviceowner.Code
}

// NewApps returns an Apps that watches the service accounts in the apps' namespace through client. Its apps are
// serviceOwner's. Call Run to start watching.
func NewApps(client kubernetes.Interface, serviceOwner serviceowner.Code) (*Apps, error) {
	factory := informers.NewSharedInformerFactoryWithOptions(
		client,
		resyncPeriod,
		informers.WithNamespace(AppsNamespace),
	)
	a := &Apps{
		serviceAccounts: factory.Core().V1().ServiceAccounts().Informer(),
		serviceOwner:    serviceOwner,
	}
	if err := a.serviceAccounts.SetTransform(slimServiceAccount); err != nil {
		return nil, fmt.Errorf("set a transform: %w", err)
	}
	return a, nil
}

// Run watches the apps' namespace until ctx is done.
func (a *Apps) Run(ctx context.Context) {
	a.serviceAccounts.Run(ctx.Done())
}

// Synced reports whether the proxy has listed the service accounts once, so that it can identify callers.
func (a *Apps) Synced() bool {
	return a.serviceAccounts.HasSynced()
}

// WaitForSync waits until the proxy has listed the service accounts, or ctx is done or timeout passes.
func (a *Apps) WaitForSync(ctx context.Context, timeout time.Duration) bool {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	return cache.WaitForCacheSync(ctx.Done(), a.serviceAccounts.HasSynced)
}

// Identify returns the caller whose Linkerd identity is clientID, the value of l5d-client-id.
func (a *Apps) Identify(clientID string) Caller {
	name, namespace, err := ParseClientID(clientID)
	if err != nil {
		return Caller{Outcome: NoIdentity}
	}
	if namespace != AppsNamespace {
		return Caller{Outcome: OtherNamespace}
	}
	caller := Caller{ServiceAccount: name}

	object, exists, err := a.serviceAccounts.GetStore().GetByKey(AppsNamespace + "/" + name)
	if err != nil || !exists {
		caller.Outcome = UnknownServiceAccount
		return caller
	}
	account, ok := object.(*corev1.ServiceAccount)
	if !ok {
		caller.Outcome = UnknownServiceAccount
		return caller
	}
	id, ok := a.appOf(account)
	if !ok {
		caller.Outcome = NotAnApp
		return caller
	}
	caller.Outcome, caller.App = Identified, id
	return caller
}

// appOf returns the app whose release created account through the app chart, if it is one of the service
// owner's. The account must carry the release in both Helm's annotation and the chart's label, and have the name
// the chart gives the release's account, so that an account another chart or a person created doesn't pass.
func (a *Apps) appOf(account *corev1.ServiceAccount) (app.ID, bool) {
	release := account.Annotations[releaseAnnotation]
	if release == "" || account.Labels[releaseLabel] != release || account.Name != accountName(release) {
		return app.ID{}, false
	}
	id, err := app.ParseRelease(release)
	if err != nil || id.Org != a.serviceOwner {
		return app.ID{}, false
	}
	return id, true
}

// accountName is the name the app chart gives release's service account, as its fullname template does.
func accountName(release string) string {
	name := release + "-" + chartName
	if len(name) > maxNameLength {
		name = name[:maxNameLength]
	}
	return strings.TrimSuffix(name, "-")
}

// slimServiceAccount keeps a service account's name, release annotation and release label. Anything else, such as
// a DeletedFinalStateUnknown, passes unchanged.
func slimServiceAccount(object any) (any, error) {
	account, ok := object.(*corev1.ServiceAccount)
	if !ok {
		return object, nil
	}
	slim := &corev1.ServiceAccount{ObjectMeta: metav1.ObjectMeta{
		Name:            account.Name,
		Namespace:       account.Namespace,
		UID:             account.UID,
		ResourceVersion: account.ResourceVersion,
	}}
	if release, ok := account.Annotations[releaseAnnotation]; ok {
		slim.Annotations = map[string]string{releaseAnnotation: release}
	}
	if release, ok := account.Labels[releaseLabel]; ok {
		slim.Labels = map[string]string{releaseLabel: release}
	}
	return slim, nil
}
