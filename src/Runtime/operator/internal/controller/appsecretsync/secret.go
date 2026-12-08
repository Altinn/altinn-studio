package appsecretsync

import (
	"context"
	"fmt"
	"maps"
	"strings"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/log"

	"altinn.studio/operator/internal/apprelease"
)

const (
	// The chart mounts the Secret <fullname>-app-secrets, where fullname is <release>-deployment cut to 63 characters.
	chartName          = "deployment"
	chartNameMaxLength = 63
	secretNameSuffix   = "-app-secrets"

	managedByLabel = "app.kubernetes.io/managed-by"
	managedBy      = "altinn-studio-operator"
	orgLabel       = "altinn.studio/org"
	appLabel       = "altinn.studio/app"

	maxUpdateRetries = 3
)

func secretName(release string) string {
	fullName := release + "-" + chartName
	if len(fullName) > chartNameMaxLength {
		fullName = fullName[:chartNameMaxLength]
	}
	return strings.TrimSuffix(fullName, "-") + secretNameSuffix
}

func secretKey(release *helmv2.HelmRelease) client.ObjectKey {
	return client.ObjectKey{Namespace: namespace, Name: secretName(release.Spec.ReleaseName)}
}

// releaseSecret gives the release's Secret, and whether it has one. A Secret of that name the release does not own is
// errNotOwned.
func (r *Reconciler) releaseSecret(ctx context.Context, release *helmv2.HelmRelease) (*corev1.Secret, bool, error) {
	secret := &corev1.Secret{}
	key := secretKey(release)
	if err := r.k8sClient.Get(ctx, key, secret); err != nil {
		if apierrors.IsNotFound(err) {
			return nil, false, nil
		}
		return nil, false, fmt.Errorf("get the Secret: %w", err)
	}
	if !metav1.IsControlledBy(secret, release) {
		return nil, false, fmt.Errorf("%w: %s", errNotOwned, key.Name)
	}
	return secret, true, nil
}

func desiredSecret(
	key client.ObjectKey,
	release *helmv2.HelmRelease,
	deployment apprelease.AppReleaseDeploymentSpec,
	fileName string,
	content []byte,
) *corev1.Secret {
	return &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{
			Name:      key.Name,
			Namespace: key.Namespace,
			Labels: map[string]string{
				managedByLabel: managedBy,
				orgLabel:       deployment.Org.String(),
				appLabel:       deployment.App.String(),
			},
			// Not blocking the owner's deletion, the operator needs no rights on HelmReleases' finalizers.
			OwnerReferences: []metav1.OwnerReference{{
				APIVersion:         helmv2.GroupVersion.String(),
				Kind:               helmv2.HelmReleaseKind,
				Name:               release.Name,
				UID:                release.UID,
				Controller:         new(true),
				BlockOwnerDeletion: new(false),
			}},
		},
		Type: corev1.SecretTypeOpaque,
		Data: map[string][]byte{fileName: content},
	}
}

// create creates the Secret, or updates it when it is there already and the cache had not seen it yet.
func (r *Reconciler) create(ctx context.Context, release *helmv2.HelmRelease, desired *corev1.Secret) error {
	err := r.k8sClient.Create(ctx, desired)
	switch {
	case err == nil:
		return nil
	case !apierrors.IsAlreadyExists(err):
		return fmt.Errorf("create the Secret: %w", err)
	}
	current, err := r.reread(ctx, release, client.ObjectKeyFromObject(desired))
	if err != nil {
		return err
	}
	return r.update(ctx, release, current, desired)
}

// update updates the Secret when its file or labels changed. An update that conflicts is tried again on the Secret as
// the API server has it, as the operator's other controllers do.
func (r *Reconciler) update(
	ctx context.Context,
	release *helmv2.HelmRelease,
	current *corev1.Secret,
	desired *corev1.Secret,
) error {
	key := client.ObjectKeyFromObject(desired)
	for attempt := range maxUpdateRetries {
		if upToDate(current, desired) {
			return nil
		}
		err := r.k8sClient.Update(ctx, withDesired(current, desired))
		if err == nil {
			return nil
		}
		if !apierrors.IsConflict(err) {
			return fmt.Errorf("update the Secret: %w", err)
		}
		log.FromContext(ctx).Info("conflict updating the app's Secret, retrying",
			"secret", key.Name, "attempt", attempt+1)
		if current, err = r.reread(ctx, release, key); err != nil {
			return err
		}
	}
	return fmt.Errorf("%w: %s after %d attempts", errUpdateRetryExhausted, key.Name, maxUpdateRetries)
}

func withDesired(current *corev1.Secret, desired *corev1.Secret) *corev1.Secret {
	updated := current.DeepCopy()
	updated.Data = desired.Data
	if updated.Labels == nil {
		updated.Labels = map[string]string{}
	}
	maps.Copy(updated.Labels, desired.Labels)
	return updated
}

// reread reads the Secret from the API server, since the cache may not have the change that conflicted yet.
func (r *Reconciler) reread(
	ctx context.Context,
	release *helmv2.HelmRelease,
	key client.ObjectKey,
) (*corev1.Secret, error) {
	current := &corev1.Secret{}
	if err := r.apiReader.Get(ctx, key, current); err != nil {
		return nil, fmt.Errorf("reread the Secret: %w", err)
	}
	if !metav1.IsControlledBy(current, release) {
		return nil, fmt.Errorf("%w: %s", errNotOwned, key.Name)
	}
	return current, nil
}

func upToDate(current *corev1.Secret, desired *corev1.Secret) bool {
	for name, value := range desired.Labels {
		if current.Labels[name] != value {
			return false
		}
	}
	return maps.EqualFunc(current.Data, desired.Data, func(a, b []byte) bool { return string(a) == string(b) })
}
