// Package appsecretsync writes the secrets each v9 app may read from its service owner's vault into a Secret, which
// the app chart mounts into the app's runtime directory. A refresher lists the vault, and the runs write the apps'
// Secrets from its latest listing.
package appsecretsync

import (
	"context"
	"errors"
	"fmt"
	"net/http"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	ctrl "sigs.k8s.io/controller-runtime"
	"sigs.k8s.io/controller-runtime/pkg/builder"
	"sigs.k8s.io/controller-runtime/pkg/client"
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

// +kubebuilder:rbac:groups="",resources=secrets,verbs=get;list;watch;create;update
// +kubebuilder:rbac:groups=helm.toolkit.fluxcd.io,resources=helmreleases,verbs=get;list;watch

const (
	controllerName = "appsecretsync"

	// namespace is where the apps' HelmReleases, their Secrets and the vault credential are.
	namespace = "default"
)

var (
	errNoFile     = errors.New("the runtime version has no app secrets file")
	errDeployment = errors.New("the HelmRelease's app release deployment cannot be read")

	errUpdateRetryExhausted = errors.New("the Secret kept changing while the operator updated it")
)

// Reconciler writes each v9 app's Secret of app secrets.
type Reconciler struct {
	runtime   rt.Runtime
	k8sClient client.Client
	// apiReader reads past the manager's cache, for the Secret an update conflicted with.
	apiReader client.Reader
	refresher *refresher
	contract  app.Contract
}

// NewReconciler makes the controller. apiReader is the manager's, and transport reaches Azure: http.DefaultTransport
// outside tests.
func NewReconciler(
	runtime rt.Runtime,
	k8sClient client.Client,
	apiReader client.Reader,
	contract app.Contract,
	transport http.RoundTripper,
) *Reconciler {
	return &Reconciler{
		runtime:   runtime,
		k8sClient: k8sClient,
		apiReader: apiReader,
		contract:  contract,
		refresher: newRefresher(runtime, k8sClient, transport),
	}
}

// SetupWithManager runs the controller on the apps' HelmReleases and their Secrets, and the refresher on the leader.
func (r *Reconciler) SetupWithManager(mgr ctrl.Manager) error {
	if err := ctrl.NewControllerManagedBy(mgr).
		Named(controllerName).
		For(&helmv2.HelmRelease{}, builder.WithPredicates(releaseChanges)).
		Owns(&corev1.Secret{}, builder.WithPredicates(inNamespace)).
		WatchesRawSource(
			source.Channel(r.refresher.events, &handler.TypedEnqueueRequestForObject[*helmv2.HelmRelease]{}),
		).
		Complete(telemetry.QuietOnCancel(r)); err != nil {
		return fmt.Errorf("complete the %s controller: %w", controllerName, err)
	}
	if err := mgr.Add(r.refresher); err != nil {
		return fmt.Errorf("add the %s refresher: %w", controllerName, err)
	}
	return nil
}

var inNamespace = predicate.NewPredicateFuncs(func(object client.Object) bool {
	return object.GetNamespace() == namespace
})

// releaseChanges are the changes to a HelmRelease that start a run: a v9 release's spec or annotations, which hold all
// a run reads. helm-controller writes a release's status on each of its own runs, which changes neither.
var releaseChanges = predicate.And(
	inNamespace,
	predicate.NewPredicateFuncs(func(object client.Object) bool {
		_, v9 := object.GetAnnotations()[apprelease.AppReleaseDeploymentAnnotation]
		return v9
	}),
	predicate.Or(predicate.GenerationChangedPredicate{}, predicate.AnnotationChangedPredicate{}),
)

// Reconcile writes the Secret of a v9 app's HelmRelease from the refresher's latest listing. A Secret goes with its
// HelmRelease, and a release back on v8 keeps it until then.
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
			return ctrl.Result{}, nil
		}
		commontelemetry.SetError(span, "get_helmrelease", err)
		return ctrl.Result{}, fmt.Errorf("get the HelmRelease: %w", err)
	}
	if _, v9 := release.Annotations[apprelease.AppReleaseDeploymentAnnotation]; !v9 {
		return ctrl.Result{}, nil
	}

	err := r.write(ctx, span, release)
	switch {
	case err == nil, errors.Is(err, errNoListing):
		// Without a listing, the app keeps its Secret, and a new app waits. The refresher reports why, and runs the app
		// again once it has one.
		return ctrl.Result{}, nil
	case errors.Is(err, errDeployment), errors.Is(err, errNoFile):
		commontelemetry.SetError(span, errorType(err), err)
		// Trying again gives the same. A deploy or a new operator fixes it, and each runs the app again.
		//nolint:wrapcheck // controller-runtime reads a terminal error as it is.
		return ctrl.Result{}, reconcile.TerminalError(err)
	default:
		commontelemetry.SetError(span, errorType(err), err)
		return ctrl.Result{}, err
	}
}

func (r *Reconciler) write(ctx context.Context, span trace.Span, release *helmv2.HelmRelease) error {
	key := secretKey(release)
	span.SetAttributes(attribute.String("altinn.operator.appsecretsync.secret", key.Name))
	current, found, err := r.releaseSecret(ctx, release)
	if err != nil {
		return err
	}
	if !found {
		// A new app gets a listing of the vault as it is now. Until then, it gets the latest one.
		r.refresher.nudge()
	}

	deployment, err := apprelease.ReadAppReleaseDeployment(release)
	if err != nil {
		return fmt.Errorf("%w: %w", errDeployment, err)
	}
	onVersion, err := deployment.Release(r.contract)
	if err != nil {
		return fmt.Errorf("%w: %w", errDeployment, err)
	}
	// The vault's secrets are the one file every app has. Another writer, such as cnpgsync, writes the optional ones.
	var vaultFile string
	var kept []string
	for _, file := range onVersion.Setup().RuntimeDirectory.AppSecrets.Files {
		switch {
		case file.Optional:
			kept = append(kept, file.Name)
		case vaultFile != "":
			return fmt.Errorf("%w: runtime version %d has more than one", errNoFile, onVersion.RuntimeVersion())
		default:
			vaultFile = file.Name
		}
	}
	if vaultFile == "" {
		return fmt.Errorf("%w: runtime version %d", errNoFile, onVersion.RuntimeVersion())
	}

	listing, err := r.listing()
	if err != nil {
		return err
	}
	file, err := listing.File(deployment.App, deployment.AppSpec.ForEnvironment(deployment.Environment).Secrets)
	if err != nil {
		return fmt.Errorf("make the app's file: %w", err)
	}
	if len(file.Missing) > 0 {
		span.SetAttributes(attribute.StringSlice("altinn.operator.appsecretsync.missing", file.Missing))
		log.FromContext(ctx).Info("the app lists secrets its vault does not have",
			"app", deployment.ID().String(), "missing", file.Missing)
	}

	desired := desiredSecret(key, release, deployment, vaultFile, file.Content())
	if !found {
		return r.create(ctx, desired, kept)
	}
	return r.update(ctx, current, desired, kept)
}

// errorType names a failed run's cause on its span and in the run metric.
func errorType(err error) string {
	switch {
	case errors.Is(err, errNoCredential):
		return "credential_missing"
	case errors.Is(err, errCredentialUnreadable):
		return "credential_unreadable"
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
	case errors.Is(err, errDeployment):
		return "app_release_deployment_unreadable"
	case errors.Is(err, errNoFile):
		return "no_app_secrets_file"
	case errors.Is(err, context.Canceled), errors.Is(err, context.DeadlineExceeded):
		return "canceled"
	default:
		return "write_secret"
	}
}
