package appsecretsync

import (
	"context"
	"errors"
	"fmt"
	"maps"
	"strings"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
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

	// deploymentHashAnnotation is the hash of the app release deployment the Secret was last written for.
	deploymentHashAnnotation = "altinn.studio/app-release-deployment-hash"

	// maxUpdateRetries is how many times a run updates the Secret when the update conflicts with another change.
	maxUpdateRetries = 3
)

// secretName is the name the chart mounts the app's Secret by.
func secretName(release string) string {
	fullName := release + "-" + chartName
	if len(fullName) > chartNameMaxLength {
		fullName = fullName[:chartNameMaxLength]
	}
	return strings.TrimSuffix(fullName, "-") + secretNameSuffix
}

// secretKey is the Secret the chart mounts for the HelmRelease's Helm release.
func secretKey(release *helmv2.HelmRelease) client.ObjectKey {
	return client.ObjectKey{Namespace: namespace, Name: secretName(release.Spec.ReleaseName)}
}

// releaseSecret gives the release's Secret, and whether it has one. A Secret with its name that the release does not
// own is errNotOwned.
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
	deploymentHash string,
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
			Annotations: map[string]string{deploymentHashAnnotation: deploymentHash},
			// The operator needs no rights on the HelmRelease's finalizers when the owner does not block deletion.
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

// apply creates the Secret when the release has none, and updates it otherwise.
func (r *Reconciler) apply(
	ctx context.Context,
	release *helmv2.HelmRelease,
	current *corev1.Secret,
	desired *corev1.Secret,
) error {
	if current == nil {
		return r.create(ctx, release, desired)
	}
	return r.update(ctx, release, current, desired)
}

// create creates the Secret. When the Secret is there already, which the cache had not seen yet, it updates it
// instead.
func (r *Reconciler) create(ctx context.Context, release *helmv2.HelmRelease, desired *corev1.Secret) error {
	err := r.k8sClient.Create(ctx, desired)
	switch {
	case err == nil:
		return nil
	case !apierrors.IsAlreadyExists(err):
		return fmt.Errorf("create the Secret: %w", err)
	}
	current, err := r.refresh(ctx, release, client.ObjectKeyFromObject(desired))
	if err != nil {
		return err
	}
	return r.update(ctx, release, current, desired)
}

// update updates the Secret when its file, deployment hash or labels changed. An update that conflicts with a change
// since the Secret was read is tried again on the Secret as the API server has it, as the operator's other controllers
// do.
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
		if current, err = r.refresh(ctx, release, key); err != nil {
			return err
		}
	}
	return fmt.Errorf("%w: %s after %d attempts", errUpdateRetryExhausted, key.Name, maxUpdateRetries)
}

// createWithoutSecrets creates the Secret of a new app in a cluster without a vault credential, so that the app's pods
// start. When the create finds the Secret, which the cache had not seen yet, the app has a Secret, and keeps it.
func (r *Reconciler) createWithoutSecrets(ctx context.Context, desired *corev1.Secret) (state, error) {
	err := r.k8sClient.Create(ctx, desired)
	switch {
	case apierrors.IsAlreadyExists(err):
		return stateKept, fmt.Errorf("%w, and the app has the Secret %s already", errNoCredential, desired.Name)
	case err != nil:
		return stateWaiting, fmt.Errorf("create the Secret: %w", err)
	default:
		return stateCurrent, nil
	}
}

// withDesired gives the Secret with the desired file, deployment hash and labels.
func withDesired(current *corev1.Secret, desired *corev1.Secret) *corev1.Secret {
	updated := current.DeepCopy()
	updated.Data = desired.Data
	if updated.Annotations == nil {
		updated.Annotations = map[string]string{}
	}
	updated.Annotations[deploymentHashAnnotation] = desired.Annotations[deploymentHashAnnotation]
	if updated.Labels == nil {
		updated.Labels = map[string]string{}
	}
	maps.Copy(updated.Labels, desired.Labels)
	return updated
}

// refresh reads the Secret from the API server, since the cache may not have the change that conflicted yet, and
// checks it is still the release's.
func (r *Reconciler) refresh(
	ctx context.Context,
	release *helmv2.HelmRelease,
	key client.ObjectKey,
) (*corev1.Secret, error) {
	current := &corev1.Secret{}
	if err := r.apiReader.Get(ctx, key, current); err != nil {
		return nil, fmt.Errorf("refresh the Secret: %w", err)
	}
	if !metav1.IsControlledBy(current, release) {
		return nil, fmt.Errorf("%w: %s", errNotOwned, key.Name)
	}
	return current, nil
}

// upToDate tells whether the Secret has the desired file, deployment hash and labels.
func upToDate(current *corev1.Secret, desired *corev1.Secret) bool {
	for name, value := range desired.Labels {
		if current.Labels[name] != value {
			return false
		}
	}
	return maps.EqualFunc(current.Data, desired.Data, func(a, b []byte) bool { return string(a) == string(b) }) &&
		current.Annotations[deploymentHashAnnotation] == desired.Annotations[deploymentHashAnnotation]
}

// removeSecret deletes the Secret of a HelmRelease that has no runtime version any more, once the release without
// one has rolled out, so that no v9 pod still mounts it.
func (r *Reconciler) removeSecret(ctx context.Context, release *helmv2.HelmRelease) error {
	if !rolledOut(release) {
		return nil
	}
	secret, found, err := r.releaseSecret(ctx, release)
	switch {
	case errors.Is(err, errNotOwned):
		// Not the operator's to delete.
		return nil
	case err != nil:
		return err
	case !found:
		return nil
	}
	// The UID makes sure the Secret deleted is the one the cache showed, and not another that took its name.
	err = r.k8sClient.Delete(ctx, secret, client.Preconditions{UID: &secret.UID})
	if client.IgnoreNotFound(err) != nil {
		return fmt.Errorf("delete the Secret %s: %w", secret.Name, err)
	}
	log.FromContext(ctx).Info("deleted the app secrets of a release without a runtime version",
		"helmRelease", release.Name, "secret", secret.Name)
	return nil
}

// rolledOut tells whether helm-controller has rolled out the release's generation: it is Ready at that generation.
// A suspended release has not, though helm-controller records its generation as observed and leaves Ready as it was.
func rolledOut(release *helmv2.HelmRelease) bool {
	ready := apimeta.FindStatusCondition(release.Status.Conditions, "Ready")
	return !release.Spec.Suspend && release.Status.ObservedGeneration == release.Generation && ready != nil &&
		ready.Status == metav1.ConditionTrue && ready.ObservedGeneration == release.Generation
}
