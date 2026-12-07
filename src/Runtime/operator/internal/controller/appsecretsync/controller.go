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

	// secretNameSuffix follows the chart's name for the app's objects, <org>-<app>-deployment, as the operator's other
	// Secrets for an app do.
	secretNameSuffix = "-deployment-app-secrets"

	managedByLabel = "app.kubernetes.io/managed-by"
	managedBy      = "altinn-studio-operator"
	orgLabel       = "altinn.studio/org"
	appLabel       = "altinn.studio/app"

	// deploymentHashAnnotation is the hash of the app release deployment the Secret was last written for. Another deploy
	// reads the vault again before it writes, so that it gets a secret the service owner added just before the deploy.
	deploymentHashAnnotation = "altinn.studio/app-release-deployment-hash"

	// maxSecretSize is what a Kubernetes Secret's data holds at most.
	maxSecretSize = 1024 * 1024
)

// The named cases a run fails with, besides the vault's in package appsecrets.
var (
	errNoCredential = errors.New("the cluster has no vault credential")
	errNotOwned     = errors.New("a Secret with the app secrets' name is not the operator's")
	errTooLarge     = errors.New("the app's secrets are more than a Secret holds")
	errNoFile       = errors.New("the runtime version has no app secrets file")
	errDeployment   = errors.New("the HelmRelease's app release deployment cannot be read")
)

// ClientFactory makes a client of the vault a credential reads.
type ClientFactory func(appsecrets.Credential) (appsecrets.SecretsClient, error)

// Reconciler writes each v9 app's Secret of app secrets.
type Reconciler struct {
	listedAt  time.Time
	runtime   rt.Runtime
	k8sClient client.Client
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

// NewReconciler makes the controller. newClient is appsecrets.NewClient outside tests.
func NewReconciler(
	runtime rt.Runtime,
	k8sClient client.Client,
	contract app.Contract,
	newClient ClientFactory,
) *Reconciler {
	return &Reconciler{
		runtime:   runtime,
		k8sClient: k8sClient,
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
		if errors.Is(err, errDeployment) || errors.Is(err, errNotOwned) || errors.Is(err, errTooLarge) {
			// Only a new release or a change to the Secret fixes these, and both start a run.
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
		return stateWaiting, fmt.Errorf("%w: %w", errDeployment, err)
	}
	onVersion, err := deployment.Release(r.contract)
	if err != nil {
		return stateWaiting, fmt.Errorf("%w: %w", errDeployment, err)
	}
	files := onVersion.Setup().RuntimeDirectory.AppSecrets.Files
	if len(files) != 1 {
		return stateWaiting, fmt.Errorf("%w: runtime version %d", errNoFile, onVersion.RuntimeVersion())
	}
	key := client.ObjectKey{Namespace: namespace, Name: deployment.ReleaseName() + secretNameSuffix}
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
	if err := r.apply(ctx, current, desired); err != nil {
		return failed, err
	}
	return outcome, nil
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
		return []byte("{}"), stateCurrent, nil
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

// apply creates the Secret, or updates it when its file or deployment hash changed.
func (r *Reconciler) apply(ctx context.Context, current *corev1.Secret, desired *corev1.Secret) error {
	if current == nil {
		if err := r.k8sClient.Create(ctx, desired); err != nil {
			return fmt.Errorf("create the Secret: %w", err)
		}
		return nil
	}
	deploymentHash := desired.Annotations[deploymentHashAnnotation]
	if maps.EqualFunc(current.Data, desired.Data, func(a, b []byte) bool { return string(a) == string(b) }) &&
		current.Annotations[deploymentHashAnnotation] == deploymentHash {
		return nil
	}
	updated := current.DeepCopy()
	updated.Data = desired.Data
	if updated.Annotations == nil {
		updated.Annotations = map[string]string{}
	}
	updated.Annotations[deploymentHashAnnotation] = deploymentHash
	if updated.Labels == nil {
		updated.Labels = map[string]string{}
	}
	maps.Copy(updated.Labels, desired.Labels)
	if err := r.k8sClient.Update(ctx, updated); err != nil {
		return fmt.Errorf("update the Secret: %w", err)
	}
	return nil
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
	if release.Status.ObservedGeneration != release.Generation ||
		!apimeta.IsStatusConditionTrue(release.Status.Conditions, "Ready") {
		return nil
	}
	secrets := &corev1.SecretList{}
	if err := r.k8sClient.List(ctx, secrets,
		client.InNamespace(namespace), client.MatchingLabels{managedByLabel: managedBy},
	); err != nil {
		return fmt.Errorf("list the operator's Secrets: %w", err)
	}
	for i := range secrets.Items {
		secret := &secrets.Items[i]
		if !metav1.IsControlledBy(secret, release) {
			continue
		}
		if err := r.k8sClient.Delete(ctx, secret); client.IgnoreNotFound(err) != nil {
			return fmt.Errorf("delete the Secret %s: %w", secret.Name, err)
		}
		log.FromContext(ctx).Info("deleted the app secrets of a release without a runtime version",
			"helmRelease", release.Name, "secret", secret.Name)
	}
	return nil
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

func (r *Reconciler) list(ctx context.Context, vault *appsecrets.Vault) (*appsecrets.Listing, error) {
	listing, err := vault.List(ctx)
	if err != nil {
		return nil, fmt.Errorf("list the vault: %w", err)
	}
	r.mu.Lock()
	if r.vault == vault {
		r.listing, r.listedAt = listing, r.runtime.GetClock().Now()
	}
	r.mu.Unlock()
	return listing, nil
}

// currentVault gives the vault of the cluster's credential. It makes a new client when the credential changes.
func (r *Reconciler) currentVault(ctx context.Context) (*appsecrets.Vault, error) {
	secret := &corev1.Secret{}
	key := client.ObjectKey{Namespace: namespace, Name: credentialSecretName}
	if err := r.k8sClient.Get(ctx, key, secret); apierrors.IsNotFound(err) {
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

func hash(content []byte) string {
	sum := sha256.Sum256(content)
	return hex.EncodeToString(sum[:])
}
