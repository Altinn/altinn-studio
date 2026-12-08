// Package appsecretsync writes the secrets each v9 app may read from its service owner's vault into a Secret, which
// the app chart mounts into the app's runtime directory.
package appsecretsync

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"maps"
	"strings"
	"sync"
	"time"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/types"
	ctrl "sigs.k8s.io/controller-runtime"
	"sigs.k8s.io/controller-runtime/pkg/builder"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/event"
	"sigs.k8s.io/controller-runtime/pkg/handler"
	"sigs.k8s.io/controller-runtime/pkg/log"
	"sigs.k8s.io/controller-runtime/pkg/predicate"
	"sigs.k8s.io/controller-runtime/pkg/reconcile"
	"sigs.k8s.io/controller-runtime/pkg/source"

	"altinn.studio/common/domain/app"
	commontelemetry "altinn.studio/common/telemetry"

	"altinn.studio/operator/internal/apprelease"
	"altinn.studio/operator/internal/appsecrets"
	rt "altinn.studio/operator/internal/runtime"
	"altinn.studio/operator/internal/telemetry"
)

// +kubebuilder:rbac:groups="",resources=secrets,verbs=get;list;watch;create;update;delete
// +kubebuilder:rbac:groups=helm.toolkit.fluxcd.io,resources=helmreleases,verbs=get;list;watch

const (
	controllerName      = "appsecretsync"
	vaultControllerName = "appsecretsync_vault"

	// namespace is where the apps' HelmReleases, their Secrets and the vault credential are.
	namespace = "default"

	// The Secret every runtime cluster has for v8 apps that read Key Vault, with the service principal of the service
	// owner's vault. v9 app pods do not mount it.
	credentialSecretName = "altinn-appsettings-secret"      //nolint:gosec // The name of a Secret.
	credentialSecretKey  = "altinn-appsettings-secret.json" //nolint:gosec // The name of a key in it.

	// The chart mounts the Secret <fullname>-app-secrets, where fullname is <release>-deployment cut to 63 characters.
	chartName          = "deployment"
	chartNameMaxLength = 63
	secretNameSuffix   = "-app-secrets"

	managedByLabel = "app.kubernetes.io/managed-by"
	managedBy      = "altinn-studio-operator"
	orgLabel       = "altinn.studio/org"
	appLabel       = "altinn.studio/app"

	// deploymentHashAnnotation is the hash of the app release deployment the Secret was last written for. Another deploy
	// reads the vault again before it writes, so that it gets a secret the service owner added just before the deploy.
	deploymentHashAnnotation = "altinn.studio/app-release-deployment-hash"

	// maxUpdateRetries is how many times a run updates the Secret when the update conflicts with another change.
	maxUpdateRetries = 3

	// maxSecretSize is what a Kubernetes Secret's data holds at most.
	maxSecretSize = 1024 * 1024
)

// The named cases a run fails with, besides the vault's in package appsecrets.
var (
	errNoCredential = errors.New("the cluster has no vault credential")
	// errCredentialChanged is a listing of a vault the credential no longer reads, since the credential changed while
	// the operator listed it.
	errCredentialChanged = errors.New("the vault credential changed while the vault was listed")
	errNotOwned          = errors.New("a Secret with the app secrets' name is not the operator's")
	errTooLarge          = errors.New("the app's secrets are more than a Secret holds")
	errNoFile            = errors.New("the runtime version has no app secrets file")
	errDeployment        = errors.New("the HelmRelease's app release deployment cannot be read")

	errUpdateRetryExhausted = errors.New("the Secret kept changing while the operator updated it")
)

// ClientFactory makes a client of the vault a credential reads.
type ClientFactory func(appsecrets.Credential) (appsecrets.SecretsClient, error)

// Reconciler writes each v9 app's Secret of app secrets.
type Reconciler struct {
	// listedAt is when the current listing started, and listStarted when the listing whose outcome was last kept
	// started, successful or not. An outcome of a listing that started earlier is dropped.
	listedAt    time.Time
	listStarted time.Time
	// listErr is the error of the listing whose outcome was last kept, if it failed.
	listErr   error
	runtime   rt.Runtime
	k8sClient client.Client
	// apiReader reads past the manager's cache.
	apiReader client.Reader
	newClient ClientFactory
	events    chan event.TypedGenericEvent[*helmv2.HelmRelease]
	states    map[types.NamespacedName]state
	vault     *appsecrets.Vault
	listing   *appsecrets.Listing
	// credentialHash is the hash of the credential the vault was made with.
	credentialHash string
	contract       app.Contract
	mu             sync.Mutex
}

// NewReconciler makes the controller. apiReader is the manager's, and newClient is appsecrets.NewClient outside tests.
func NewReconciler(
	runtime rt.Runtime,
	k8sClient client.Client,
	apiReader client.Reader,
	contract app.Contract,
	newClient ClientFactory,
) *Reconciler {
	return &Reconciler{
		runtime:   runtime,
		k8sClient: k8sClient,
		apiReader: apiReader,
		contract:  contract,
		newClient: newClient,
		events:    make(chan event.TypedGenericEvent[*helmv2.HelmRelease], 1024),
		states:    map[types.NamespacedName]state{},
	}
}

// SetupWithManager runs the controller on the apps' HelmReleases and Secrets, and the vault's listing every poll
// interval.
func (r *Reconciler) SetupWithManager(mgr ctrl.Manager) error {
	inNamespace := predicate.NewPredicateFuncs(func(object client.Object) bool {
		return object.GetNamespace() == namespace
	})
	if err := ctrl.NewControllerManagedBy(mgr).
		Named(controllerName).
		For(&helmv2.HelmRelease{}, builder.WithPredicates(inNamespace)).
		Owns(&corev1.Secret{}, builder.WithPredicates(inNamespace)).
		WatchesRawSource(source.Channel(r.events, &handler.TypedEnqueueRequestForObject[*helmv2.HelmRelease]{})).
		Complete(telemetry.QuietOnCancel(r)); err != nil {
		return fmt.Errorf("complete the %s controller: %w", controllerName, err)
	}
	if err := mgr.Add(&poller{reconciler: r}); err != nil {
		return fmt.Errorf("add the %s poller: %w", controllerName, err)
	}
	return r.registerMetrics()
}

// Reconcile writes the Secret of one app's HelmRelease.
func (r *Reconciler) Reconcile(ctx context.Context, req ctrl.Request) (ctrl.Result, error) {
	ctx, span := telemetry.StartRun(ctx, controllerName, "appsecretsync.Reconcile",
		telemetry.AttrObjectKind.String(helmv2.HelmReleaseKind),
		telemetry.AttrObjectNamespace.String(req.Namespace),
		telemetry.AttrObjectName.String(req.Name),
	)
	defer span.End()

	release := &helmv2.HelmRelease{}
	if err := r.k8sClient.Get(ctx, req.NamespacedName, release); err != nil {
		if apierrors.IsNotFound(err) {
			// Kubernetes deletes the Secret with the HelmRelease that owns it.
			r.setState(req.NamespacedName, "")
			return ctrl.Result{}, nil
		}
		commontelemetry.SetError(span, "get_helmrelease", err)
		return ctrl.Result{}, fmt.Errorf("get the HelmRelease: %w", err)
	}

	if _, onRuntimeVersion := release.Annotations[apprelease.AppReleaseDeploymentAnnotation]; !onRuntimeVersion {
		r.setState(req.NamespacedName, "")
		if err := r.removeSecret(ctx, release); err != nil {
			commontelemetry.SetError(span, "delete_secret", err)
			return ctrl.Result{}, err
		}
		return ctrl.Result{}, nil
	}

	outcome, err := r.write(ctx, span, release)
	r.setState(req.NamespacedName, outcome)
	if err != nil {
		commontelemetry.SetError(span, errorType(err), err)
		if errors.Is(err, errDeployment) || errors.Is(err, errTooLarge) {
			// Only a new release or a change to the Secret fixes these, and both start a run. A Secret that is not
			// the operator's is tried again: its deletion starts no run, since the release does not own it.
			//nolint:wrapcheck // controller-runtime reads a terminal error as it is.
			return ctrl.Result{}, reconcile.TerminalError(err)
		}
		return ctrl.Result{}, err
	}
	return ctrl.Result{}, nil
}

// write writes the app's Secret, and gives the app's state.
func (r *Reconciler) write(ctx context.Context, span trace.Span, release *helmv2.HelmRelease) (state, error) {
	deployment, err := apprelease.ReadAppReleaseDeployment(release)
	if err != nil {
		return r.stateUnwritten(ctx, release), fmt.Errorf("%w: %w", errDeployment, err)
	}
	onVersion, err := deployment.Release(r.contract)
	if err != nil {
		return r.stateUnwritten(ctx, release), fmt.Errorf("%w: %w", errDeployment, err)
	}
	files := onVersion.Setup().RuntimeDirectory.AppSecrets.Files
	if len(files) != 1 {
		return r.stateUnwritten(ctx, release), fmt.Errorf("%w: runtime version %d", errNoFile,
			onVersion.RuntimeVersion())
	}
	key := client.ObjectKey{Namespace: namespace, Name: secretName(deployment.ReleaseName())}
	span.SetAttributes(attribute.String("altinn.operator.appsecretsync.secret", key.Name))

	current := &corev1.Secret{}
	if getErr := r.k8sClient.Get(ctx, key, current); apierrors.IsNotFound(getErr) {
		current = nil
	} else if getErr != nil {
		return stateWaiting, fmt.Errorf("get the Secret: %w", getErr)
	} else if !metav1.IsControlledBy(current, release) {
		return stateKept, fmt.Errorf("%w: %s", errNotOwned, key.Name)
	}
	failed := stateWaiting
	if current != nil {
		failed = stateKept
	}

	deploymentHash := hash([]byte(release.Annotations[apprelease.AppReleaseDeploymentAnnotation]))
	fresh := current == nil || current.Annotations[deploymentHashAnnotation] != deploymentHash
	content, outcome, err := r.content(ctx, span, deployment, fresh, current == nil)
	if err != nil {
		return failed, err
	}
	if len(content) > maxSecretSize {
		return failed, fmt.Errorf("%w: %d bytes", errTooLarge, len(content))
	}
	desired := r.desiredSecret(key, release, deployment, files[0].Name, content, deploymentHash)
	if err := r.apply(ctx, release, current, desired, outcome != stateNoVault); err != nil {
		if errors.Is(err, errNoCredential) {
			return stateKept, err
		}
		return failed, err
	}
	if outcome == stateNoVault {
		return stateCurrent, nil
	}
	return outcome, nil
}

// stateUnwritten gives the state of an app whose run writes nothing: kept when the release has its Secret, and
// waiting when it has none.
func (r *Reconciler) stateUnwritten(ctx context.Context, release *helmv2.HelmRelease) state {
	if _, found, err := r.releaseSecret(ctx, release); err == nil && found {
		return stateKept
	}
	return stateWaiting
}

// releaseSecret gives the Secret the release owns under the name the chart mounts, and whether it has one.
func (r *Reconciler) releaseSecret(ctx context.Context, release *helmv2.HelmRelease) (*corev1.Secret, bool, error) {
	if release.Spec.ReleaseName == "" {
		return nil, false, nil
	}
	secret := &corev1.Secret{}
	key := client.ObjectKey{Namespace: namespace, Name: secretName(release.Spec.ReleaseName)}
	if err := r.k8sClient.Get(ctx, key, secret); err != nil {
		if apierrors.IsNotFound(err) {
			return nil, false, nil
		}
		return nil, false, fmt.Errorf("get the Secret: %w", err)
	}
	return secret, metav1.IsControlledBy(secret, release), nil
}

// content gives the app's file, from the latest listing of the vault, or from a new one when fresh is set.
func (r *Reconciler) content(
	ctx context.Context,
	span trace.Span,
	deployment apprelease.AppReleaseDeploymentSpec,
	fresh bool,
	newApp bool,
) ([]byte, state, error) {
	listing, err := r.currentListing(ctx, fresh)
	if errors.Is(err, errNoCredential) && newApp {
		// Without a vault, the app has no secrets.
		return []byte("{}"), stateNoVault, nil
	}
	if err != nil {
		return nil, "", err
	}
	file, err := listing.File(ctx, deployment.App, deployment.AppSpec.ForEnvironment(deployment.Environment).Secrets)
	if err != nil {
		return nil, "", fmt.Errorf("make the app's file: %w", err)
	}
	span.SetAttributes(attribute.Int("altinn.operator.appsecretsync.secrets", file.Secrets))
	if len(file.Missing) == 0 {
		return file.Content(), stateCurrent, nil
	}
	span.SetAttributes(attribute.StringSlice("altinn.operator.appsecretsync.missing", file.Missing))
	log.FromContext(ctx).Info("the app lists secrets its vault does not have",
		"app", deployment.ID().String(), "missing", file.Missing)
	return file.Content(), stateIncomplete, nil
}

// apply creates the Secret, or updates it when its file, deployment hash or labels changed. An update that conflicts
// with a change since the Secret was read is tried again on the Secret as the API server has it, as the operator's
// other controllers do. fromVault is false for the file of a new app without a vault credential, which only a new
// Secret gets: when the create finds the Secret there already, the cache had not seen it, and it stays as it is.
func (r *Reconciler) apply(
	ctx context.Context,
	release *helmv2.HelmRelease,
	current *corev1.Secret,
	desired *corev1.Secret,
	fromVault bool,
) error {
	key := client.ObjectKeyFromObject(desired)
	if current == nil {
		existing, created, err := r.create(ctx, release, desired)
		if created || err != nil {
			return err
		}
		if !fromVault {
			return fmt.Errorf("%w, and the app has the Secret %s already", errNoCredential, key.Name)
		}
		current = existing
	}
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

// create creates the Secret. When the Secret is there already, which the cache had not seen yet, it gives the Secret
// to update instead.
func (r *Reconciler) create(
	ctx context.Context,
	release *helmv2.HelmRelease,
	desired *corev1.Secret,
) (*corev1.Secret, bool, error) {
	err := r.k8sClient.Create(ctx, desired)
	if apierrors.IsAlreadyExists(err) {
		existing, refreshErr := r.refresh(ctx, release, client.ObjectKeyFromObject(desired))
		return existing, false, refreshErr
	}
	if err != nil {
		return nil, false, fmt.Errorf("create the Secret: %w", err)
	}
	return nil, true, nil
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

func (r *Reconciler) desiredSecret(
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

// removeSecret deletes the Secret of a HelmRelease that has no runtime version any more, once the release without
// one has rolled out, so that no v9 pod still mounts it.
func (r *Reconciler) removeSecret(ctx context.Context, release *helmv2.HelmRelease) error {
	if !rolledOut(release) {
		return nil
	}
	secret, found, err := r.releaseSecret(ctx, release)
	if err != nil || !found {
		return err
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

// currentListing gives the poller's latest listing, or lists the vault when fresh is set, or when the latest listing
// is older than two poll intervals.
func (r *Reconciler) currentListing(ctx context.Context, fresh bool) (*appsecrets.Listing, error) {
	vault, err := r.currentVault(ctx)
	if err != nil {
		return nil, err
	}
	r.mu.Lock()
	listing, listedAt := r.listing, r.listedAt
	r.mu.Unlock()
	maxAge := 2 * r.runtime.GetConfigMonitor().Get().AppSecretSyncController.PollInterval
	if !fresh && listing != nil && r.runtime.GetClock().Now().Sub(listedAt) < maxAge {
		return listing, nil
	}
	return r.list(ctx, vault)
}

// list lists the vault, and keeps the outcome unless a listing that started later already has: a listing for the
// latest listing, or none after a failure, so that no run writes from a listing the vault has since refused. A listing
// that a later one replaced gives the later one's outcome instead, and a listing of a vault whose credential changed
// meanwhile gives none.
func (r *Reconciler) list(ctx context.Context, vault *appsecrets.Vault) (*appsecrets.Listing, error) {
	started := r.runtime.GetClock().Now()
	listing, err := vault.List(ctx)

	r.mu.Lock()
	current := r.vault == vault
	replaced := current && started.Before(r.listStarted)
	if current && !replaced {
		r.listStarted, r.listErr = started, err
		if err != nil {
			r.listing = nil
		} else {
			r.listing, r.listedAt = listing, started
		}
	}
	latest, latestErr := r.listing, r.listErr
	r.mu.Unlock()

	switch {
	case !current:
		return nil, errCredentialChanged
	case replaced && latest != nil:
		return latest, nil
	case err != nil:
		return nil, fmt.Errorf("list the vault: %w", err)
	case replaced && latestErr != nil:
		return nil, fmt.Errorf("list the vault: a later listing failed: %w", latestErr)
	default:
		return listing, nil
	}
}

// currentVault gives the vault of the cluster's credential. It makes a new client when the credential changes.
func (r *Reconciler) currentVault(ctx context.Context) (*appsecrets.Vault, error) {
	secret := &corev1.Secret{}
	key := client.ObjectKey{Namespace: namespace, Name: credentialSecretName}
	err := r.k8sClient.Get(ctx, key, secret)
	if apierrors.IsNotFound(err) {
		// The cache can lag behind the API server. Ask it before a new app gets a file without secrets.
		err = r.apiReader.Get(ctx, key, secret)
	}
	if apierrors.IsNotFound(err) {
		return nil, errNoCredential
	} else if err != nil {
		return nil, fmt.Errorf("get the vault credential: %w", err)
	}
	content, ok := secret.Data[credentialSecretKey]
	if !ok {
		return nil, fmt.Errorf("%w: %s has no %s", appsecrets.ErrCredentialInvalid, credentialSecretName,
			credentialSecretKey)
	}
	credentialHash := hash(content)

	r.mu.Lock()
	defer r.mu.Unlock()
	if r.vault != nil && r.credentialHash == credentialHash {
		return r.vault, nil
	}
	credential, err := appsecrets.ReadCredential(content)
	if err != nil {
		return nil, fmt.Errorf("read %s: %w", credentialSecretName, err)
	}
	vaultClient, err := r.newClient(credential)
	if err != nil {
		return nil, err
	}
	r.vault, r.credentialHash, r.listing = appsecrets.NewVault(vaultClient), credentialHash, nil
	return r.vault, nil
}

// poller lists the vault every poll interval, and runs every v9 app again with the listing. A run writes the app's
// Secret only when its file changed.
type poller struct {
	reconciler *Reconciler
}

func (p *poller) NeedLeaderElection() bool { return true }

func (p *poller) Start(ctx context.Context) error {
	r := p.reconciler
	interval := r.runtime.GetConfigMonitor().Get().AppSecretSyncController.PollInterval
	ticker := r.runtime.GetClock().NewTicker(interval)
	defer ticker.Stop()
	for {
		p.poll(ctx)
		select {
		case <-ctx.Done():
			return nil
		case <-ticker.Chan():
		}
		if next := r.runtime.GetConfigMonitor().Get().AppSecretSyncController.PollInterval; next != interval {
			interval = next
			ticker.Reset(interval)
		}
	}
}

func (p *poller) poll(ctx context.Context) {
	r := p.reconciler
	ctx, span := telemetry.StartRun(ctx, vaultControllerName, "appsecretsync.ListVault")
	defer span.End()

	vault, err := r.currentVault(ctx)
	if errors.Is(err, errNoCredential) {
		// Apps without a Secret get an empty one, which their runs write when they start.
		return
	}
	if err != nil {
		commontelemetry.SetError(span, errorType(err), err)
		return
	}
	listing, err := r.list(ctx, vault)
	if err != nil {
		commontelemetry.SetError(span, errorType(err), err)
		return
	}
	span.SetAttributes(attribute.Int("altinn.operator.appsecretsync.vault_secrets", len(listing.Names())))

	releases := &helmv2.HelmReleaseList{}
	if err := r.k8sClient.List(ctx, releases, client.InNamespace(namespace)); err != nil {
		commontelemetry.SetError(span, "list_helmreleases", err)
		return
	}
	for i := range releases.Items {
		release := &releases.Items[i]
		if _, ok := release.Annotations[apprelease.AppReleaseDeploymentAnnotation]; !ok {
			continue
		}
		select {
		case r.events <- event.TypedGenericEvent[*helmv2.HelmRelease]{Object: release}:
		case <-ctx.Done():
			return
		}
	}
}

// errorType names a failed run's cause on its span and in the run metric.
func errorType(err error) string {
	switch {
	case errors.Is(err, errNoCredential):
		return "credential_missing"
	case errors.Is(err, appsecrets.ErrCredentialInvalid):
		return "credential_invalid"
	case errors.Is(err, errCredentialChanged):
		return "credential_changed"
	case errors.Is(err, appsecrets.ErrSecretUnreadable):
		return "secret_unreadable"
	case errors.Is(err, appsecrets.ErrVaultRefused):
		return "vault_refused"
	case errors.Is(err, appsecrets.ErrVaultThrottled):
		return "vault_throttled"
	case errors.Is(err, appsecrets.ErrVaultUnreachable):
		return "vault_unreachable"
	case errors.Is(err, errDeployment), errors.Is(err, errNoFile):
		return "app_release_deployment_unreadable"
	case errors.Is(err, errNotOwned):
		return "secret_not_owned"
	case errors.Is(err, errTooLarge):
		return "too_large"
	case errors.Is(err, context.Canceled), errors.Is(err, context.DeadlineExceeded):
		return "canceled"
	default:
		return "write_secret"
	}
}

// secretName is the name the chart mounts the app's Secret by.
func secretName(release string) string {
	fullName := release + "-" + chartName
	if len(fullName) > chartNameMaxLength {
		fullName = fullName[:chartNameMaxLength]
	}
	return strings.TrimSuffix(fullName, "-") + secretNameSuffix
}

func hash(content []byte) string {
	sum := sha256.Sum256(content)
	return hex.EncodeToString(sum[:])
}
