// Package appsecretsync writes the secrets each v9 app may read from its service owner's vault into a Secret, which
// the app chart mounts into the app's runtime directory.
//
// The controller runs one reconcile at a time. The vault's client, its latest listing and the apps' states belong to
// that one worker, so nothing in the package takes a lock. Only the metrics are read from another goroutine, OTel's,
// through atomics.
package appsecretsync

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"time"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	"k8s.io/client-go/util/workqueue"
	ctrl "sigs.k8s.io/controller-runtime"
	"sigs.k8s.io/controller-runtime/pkg/builder"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/controller"
	"sigs.k8s.io/controller-runtime/pkg/log"
	"sigs.k8s.io/controller-runtime/pkg/predicate"
	"sigs.k8s.io/controller-runtime/pkg/reconcile"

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
	controllerName = "appsecretsync"

	// namespace is where the apps' HelmReleases, their Secrets and the vault credential are.
	namespace = "default"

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

	errUpdateRetryExhausted = errors.New("the Secret kept changing while the operator updated it")
)

// Reconciler writes each v9 app's Secret of app secrets.
type Reconciler struct {
	runtime   rt.Runtime
	k8sClient client.Client
	// apiReader reads past the manager's cache.
	apiReader client.Reader
	vault     *vaultReader
	apps      *appStates
	contract  app.Contract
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
		vault:     newVaultReader(runtime.GetClock(), newClient),
		apps:      newAppStates(),
	}
}

// SetupWithManager runs the controller on the apps' HelmReleases and their Secrets.
func (r *Reconciler) SetupWithManager(mgr ctrl.Manager) error {
	inNamespace := predicate.NewPredicateFuncs(func(object client.Object) bool {
		return object.GetNamespace() == namespace
	})
	if err := ctrl.NewControllerManagedBy(mgr).
		Named(controllerName).
		For(&helmv2.HelmRelease{}, builder.WithPredicates(inNamespace)).
		Owns(&corev1.Secret{}, builder.WithPredicates(inNamespace)).
		WithOptions(controller.Options{
			// One run at a time, since the runs share the vault's client and its latest listing.
			MaxConcurrentReconciles: 1,
			RateLimiter:             failureRateLimiter(r.pollInterval()),
		}).
		Complete(telemetry.QuietOnCancel(r)); err != nil {
		return fmt.Errorf("complete the %s controller: %w", controllerName, err)
	}
	return r.registerMetrics()
}

// Reconcile writes the Secret of one app's HelmRelease. A v9 app runs again every poll interval, and a run lists the
// vault again once the latest listing is that old, so that every app gets what changed in the vault.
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
			r.apps.forget(req.NamespacedName)
			return ctrl.Result{}, nil
		}
		commontelemetry.SetError(span, "get_helmrelease", err)
		return ctrl.Result{}, fmt.Errorf("get the HelmRelease: %w", err)
	}

	if _, onRuntimeVersion := release.Annotations[apprelease.AppReleaseDeploymentAnnotation]; !onRuntimeVersion {
		r.apps.forget(req.NamespacedName)
		if err := r.removeSecret(ctx, release); err != nil {
			commontelemetry.SetError(span, "delete_secret", err)
			return ctrl.Result{}, err
		}
		return ctrl.Result{}, nil
	}

	outcome, err := r.write(ctx, span, release)
	r.apps.set(req.NamespacedName, outcome)
	span.SetAttributes(attrState.String(string(outcome)))
	switch {
	case errors.Is(err, errListingFailed):
		// The run that listed the vault reported why it failed. This app runs again when the next listing is due.
		return ctrl.Result{RequeueAfter: r.pollInterval()}, nil
	case errors.Is(err, errDeployment):
		commontelemetry.SetError(span, errorType(err), err)
		// Only a new deploy fixes it, and its change to the HelmRelease starts a run.
		//nolint:wrapcheck // controller-runtime reads a terminal error as it is.
		return ctrl.Result{}, reconcile.TerminalError(err)
	case err != nil:
		commontelemetry.SetError(span, errorType(err), err)
		return ctrl.Result{}, err
	}
	return ctrl.Result{RequeueAfter: r.pollInterval()}, nil
}

// failureRateLimiter makes a failed run wait longer each time it fails again, but never longer than a poll interval, so
// that every app is written again within a poll interval of the vault answering.
func failureRateLimiter(pollInterval time.Duration) workqueue.TypedRateLimiter[reconcile.Request] {
	return workqueue.NewTypedItemExponentialFailureRateLimiter[reconcile.Request](time.Second, pollInterval)
}

// write writes the app's Secret, and gives the app's state.
func (r *Reconciler) write(ctx context.Context, span trace.Span, release *helmv2.HelmRelease) (state, error) {
	key := secretKey(release)
	span.SetAttributes(attribute.String("altinn.operator.appsecretsync.secret", key.Name))
	current, found, err := r.releaseSecret(ctx, release)
	switch {
	case errors.Is(err, errNotOwned):
		return stateKept, err
	case err != nil:
		return stateWaiting, err
	}
	// unwritten is the app's state when the run writes nothing: an app keeps its Secret, and a new app waits.
	unwritten := stateWaiting
	if found {
		unwritten = stateKept
	}

	deployment, err := apprelease.ReadAppReleaseDeployment(release)
	if err != nil {
		return unwritten, fmt.Errorf("%w: %w", errDeployment, err)
	}
	onVersion, err := deployment.Release(r.contract)
	if err != nil {
		return unwritten, fmt.Errorf("%w: %w", errDeployment, err)
	}
	files := onVersion.Setup().RuntimeDirectory.AppSecrets.Files
	if len(files) != 1 {
		return unwritten, fmt.Errorf("%w: runtime version %d", errNoFile, onVersion.RuntimeVersion())
	}

	deploymentHash := hash([]byte(release.Annotations[apprelease.AppReleaseDeploymentAnnotation]))
	// A new deploy lists the vault again, so that it gets a secret the service owner added just before it.
	fresh := !found || current.Annotations[deploymentHashAnnotation] != deploymentHash
	listing, err := r.listing(ctx, fresh)
	if errors.Is(err, errNoCredential) && !found {
		// Without a vault, a new app has no secrets, and gets an empty file so that its pods start.
		empty := desiredSecret(key, release, deployment, files[0].Name, []byte("{}"), deploymentHash)
		return r.createWithoutSecrets(ctx, empty)
	}
	if err != nil {
		return unwritten, err
	}

	content, outcome, err := appFile(ctx, span, listing, deployment)
	if err != nil {
		return unwritten, err
	}
	desired := desiredSecret(key, release, deployment, files[0].Name, content, deploymentHash)
	if err := r.apply(ctx, release, current, desired); err != nil {
		return unwritten, err
	}
	return outcome, nil
}

// appFile gives the app's file from the listing, and the app's state: incomplete when the vault does not have a name
// the app lists, which the run reports.
func appFile(
	ctx context.Context,
	span trace.Span,
	listing *appsecrets.Listing,
	deployment apprelease.AppReleaseDeploymentSpec,
) ([]byte, state, error) {
	file, err := listing.File(ctx, deployment.App, deployment.AppSpec.ForEnvironment(deployment.Environment).Secrets)
	if err != nil {
		return nil, "", fmt.Errorf("make the app's file: %w", err)
	}
	if size := len(file.Content()); size > maxSecretSize {
		return nil, "", fmt.Errorf("%w: %d bytes", errTooLarge, size)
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

func (r *Reconciler) pollInterval() time.Duration {
	return r.runtime.GetConfigMonitor().Get().AppSecretSyncController.PollInterval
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
