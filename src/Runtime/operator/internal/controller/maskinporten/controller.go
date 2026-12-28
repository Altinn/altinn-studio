//nolint:gosec,nestif,predeclared // Requeue jitter needs no cryptographic randomness, and the requeue helpers are kept as they were.
package maskinporten

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"math/rand/v2"
	"sync"
	"time"

	"go.opentelemetry.io/otel"

	"go.opentelemetry.io/otel/metric"

	commontelemetry "altinn.studio/common/telemetry"
	sharedattr "altinn.studio/common/telemetry/attr"
	"altinn.studio/operator/internal/telemetry"

	goruntime "runtime"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/codes"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/runtime"
	ctrl "sigs.k8s.io/controller-runtime"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/controller"
	"sigs.k8s.io/controller-runtime/pkg/controller/controllerutil"
	"sigs.k8s.io/controller-runtime/pkg/event"
	"sigs.k8s.io/controller-runtime/pkg/log"
	"sigs.k8s.io/controller-runtime/pkg/predicate"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	"altinn.studio/operator/internal/assert"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/maskinporten"
	rt "altinn.studio/operator/internal/runtime"
)

const JsonFileName = "maskinporten-settings.json"

var (
	errSecretUpdateRetryExhausted = errors.New("failed to update secret after retries")
	errUnexpectedSecretCount      = errors.New("unexpected number of secrets found")
)

// MaskinportenClientReconciler reconciles a MaskinportenClient object.
type MaskinportenClientReconciler struct {
	client.Client

	Scheme  *runtime.Scheme
	runtime rt.Runtime
	random  *rand.Rand
	// randomMu guards random, which isn't safe for concurrent use by the parallel reconciles.
	randomMu sync.Mutex
}

func NewReconciler(
	r rt.Runtime,
	k8sClient client.Client,
	scheme *runtime.Scheme,
	random *rand.Rand,
) *MaskinportenClientReconciler {
	if random == nil {
		random = rand.New(rand.NewPCG(rand.Uint64(), rand.Uint64()))
	}
	return &MaskinportenClientReconciler{
		Client:  k8sClient,
		Scheme:  scheme,
		runtime: r,
		random:  random,
	}
}

// +kubebuilder:rbac:groups=resources.altinn.studio,resources=maskinportenclients,verbs=get;list;watch;create;update;patch;delete
// +kubebuilder:rbac:groups=resources.altinn.studio,resources=maskinportenclients/status,verbs=get;update;patch
// +kubebuilder:rbac:groups=resources.altinn.studio,resources=maskinportenclients/finalizers,verbs=update
// +kubebuilder:rbac:groups="",resources=secrets,verbs=get;list;watch;update
// +kubebuilder:rbac:groups=apps,resources=deployments,verbs=get;list;watch;patch

const (
	controllerName                = "maskinporten"
	rotationRolloutControllerName = "maskinporten_rotation_rollout"
)

// Reconcile is part of the main kubernetes reconciliation loop which aims to
// move the current state of the cluster closer to the desired state.
//
// For more details, check Reconcile and its Result here:
// - https://pkg.go.dev/sigs.k8s.io/controller-runtime@v0.17.0/pkg/reconcile
func (r *MaskinportenClientReconciler) Reconcile(ctx context.Context, kreq ctrl.Request) (ctrl.Result, error) {
	ctx, span := telemetry.StartRun(ctx, controllerName, "maskinporten.Reconcile",
		telemetry.AttrObjectKind.String("MaskinportenClient"),
		telemetry.AttrObjectNamespace.String(kreq.Namespace),
		telemetry.AttrObjectName.String(kreq.Name),
	)
	defer span.End()

	logger := log.FromContext(ctx)

	logger.Info("Reconciling MaskinportenClient")

	// Mechanics of `Reconcile`:
	// * Returning errors requeues the request (exponential backoff)
	// * Returning TerminalError makes the request not retried (still logged as error)
	// * Returning empty result means no requeue
	// * Returning result with RequeueAfter set will requeue after the specified duration
	// * Returning result with Requeue set will requeue immediately

	configValue := r.runtime.GetConfigMonitor().Get()
	assert.That(configValue != nil, "ConfigMonitor.Get() returned nil")

	req, err := r.mapRequest(ctx, kreq)
	if err != nil {
		commontelemetry.SetError(span, "map_request", err)
		return ctrl.Result{}, err
	}

	span.SetAttributes(attribute.String(sharedattr.App, req.AppId))

	err = r.loadInstance(ctx, req)
	if err != nil {
		notFoundIgnored := client.IgnoreNotFound(err)
		if notFoundIgnored != nil {
			commontelemetry.SetError(span, "get_instance", err)
			logger.Error(err, "Reconciling MaskinportenClient errored")
			return ctrl.Result{}, fmt.Errorf("ignore not found instance error: %w", notFoundIgnored)
		}
		logger.Info("Reconciling MaskinportenClient skipped, was deleted (so we have removed finalizer)..")
		return ctrl.Result{}, nil
	}
	instance := req.Instance
	logger.Info("Loaded info", "request_kind", req.Kind.String(), "generation", instance.GetGeneration())
	span.SetAttributes(
		attribute.String("altinn.operator.maskinporten.request_kind", req.Kind.String()),
		attribute.Int64("altinn.operator.object.generation", instance.GetGeneration()),
	)

	err = r.clientReconciler().Reconcile(ctx, configValue, maskinporten.Request{
		Instance: instance,
		AppId:    req.AppId,
	})
	if err != nil {
		// Check if this is a missing secret error (expected/recoverable condition)
		if _, ok := errors.AsType[*maskinporten.MissingSecretError](err); ok {
			requeueAfter, age := r.getMissingSecretRequeueAfter(configValue, req.Instance)
			logger.Info(
				"App secret not found yet, will retry later",
				"app",
				req.AppId,
				"age",
				age,
				"requeueAfter",
				requeueAfter,
			)
			// Requeue with a delay without logging as error
			return ctrl.Result{RequeueAfter: requeueAfter}, nil
		}
		if reconcileErr, ok := errors.AsType[*maskinporten.ReconcileError](err); ok {
			commontelemetry.SetError(span, reconcileErr.Type, reconcileErr.Err)
		}
		return ctrl.Result{}, err //nolint:wrapcheck // The Reconciler's errors already say where they come from.
	}

	// Only now: the SDK ignores an error status set after Ok.
	span.SetStatus(codes.Ok, "reconciled successfully")
	if req.Kind == RequestDeleteKind {
		// A deletion's commands end with RemoveFinalizer, after which the object is gone. A deletion that
		// fails returns its error above and is retried, so there's nothing to requeue.
		return ctrl.Result{}, nil
	}
	// Requeue even when nothing changed. The event filter drops the informer's periodic resyncs,
	// so this is what keeps checking for key rotation and for changes in Maskinporten.
	return ctrl.Result{RequeueAfter: r.getRequeueAfter(configValue)}, nil
}

// clientReconciler builds the application layer for a reconcile, from the runtime's current dependencies.
func (r *MaskinportenClientReconciler) clientReconciler() *maskinporten.Reconciler {
	return maskinporten.NewReconciler(
		effects{r: r, api: r.runtime.GetMaskinportenApiClient()},
		r.runtime.GetOperatorContext(),
		r.runtime.GetCrypto(),
		r.runtime.GetClock(),
		r.runtime.Tracer(),
	)
}

func (r *MaskinportenClientReconciler) getRequeueAfter(configValue *config.Config) time.Duration {
	return r.randomizeDuration(configValue.MaskinportenController.RequeueAfter, 10.0)
}

func (r *MaskinportenClientReconciler) getMissingSecretRequeueAfter(
	configValue *config.Config,
	instance *resourcesv1alpha1.MaskinportenClient,
) (time.Duration, time.Duration) {
	const minimumRetry = time.Second

	age := time.Duration(0)
	if instance != nil {
		createdAt := instance.GetCreationTimestamp().Time
		if !createdAt.IsZero() {
			now := time.Now()
			if r.runtime != nil && r.runtime.GetClock() != nil {
				now = r.runtime.GetClock().Now()
			}
			if now.After(createdAt) {
				age = now.Sub(createdAt)
			}
		}
	}

	base := getMissingSecretBaseRequeueAfter(age, configValue.MaskinportenController.RequeueAfter)
	requeue := max(r.randomizeDuration(base, 20.0), minimumRetry)
	max := configValue.MaskinportenController.RequeueAfter
	if requeue > max {
		requeue = max
	}
	return requeue, age
}

func getMissingSecretBaseRequeueAfter(age time.Duration, configuredRequeueAfter time.Duration) time.Duration {
	const minimumRetry = time.Second
	const fastRetryWindow = 5 * time.Second
	// Keep very new resources on fast retries; then grow proportionally with age.
	base := minimumRetry
	if age > fastRetryWindow {
		base = age * 2
	}
	if base < minimumRetry {
		base = minimumRetry
	}
	if configuredRequeueAfter < base {
		return configuredRequeueAfter
	}
	return base
}

func (r *MaskinportenClientReconciler) randomizeDuration(d time.Duration, perc float64) time.Duration {
	if r.random == nil {
		return d
	}
	max := int64(float64(d) * (perc / 100.0))
	if max <= 0 {
		return d
	}
	min := -max
	r.randomMu.Lock()
	defer r.randomMu.Unlock()
	return d + time.Duration(r.random.Int64N(max-min)+min)
}

const maxSecretUpdateRetries = 3

// updateSecretWithRetry updates a secret with retry on conflict.
// This handles race conditions when multiple controllers write to the same secret.
func (r *MaskinportenClientReconciler) updateSecretWithRetry(
	ctx context.Context,
	secret *corev1.Secret,
	updateFn func(*corev1.Secret) error,
	ignoreNotFound bool,
) error {
	logger := log.FromContext(ctx)
	for attempt := range maxSecretUpdateRetries {
		updatedSecret := secret.DeepCopy()
		if err := updateFn(updatedSecret); err != nil {
			return err
		}
		err := r.Update(ctx, updatedSecret)
		if err == nil {
			return nil
		}
		if ignoreNotFound && apierrors.IsNotFound(err) {
			logger.Info("secret already deleted, skipping update", "secretName", secret.Name)
			return nil
		}
		if !apierrors.IsConflict(err) {
			return fmt.Errorf("update secret: %w", err)
		}
		logger.Info("conflict updating secret, retrying",
			"attempt", attempt+1,
			"secretName", secret.Name,
		)
		if err := r.Get(ctx, client.ObjectKeyFromObject(secret), secret); err != nil {
			if ignoreNotFound && apierrors.IsNotFound(err) {
				logger.Info("secret already deleted while refreshing, skipping update", "secretName", secret.Name)
				return nil
			}
			return fmt.Errorf("refresh secret: %w", err)
		}
	}
	return fmt.Errorf("%w: %d attempts", errSecretUpdateRetryExhausted, maxSecretUpdateRetries)
}

func (r *MaskinportenClientReconciler) loadInstance(
	ctx context.Context,
	req *maskinportenClientRequest,
) error {
	ctx, span := r.runtime.Tracer().Start(ctx, "maskinporten.getInstance")
	defer span.End()

	instance := &resourcesv1alpha1.MaskinportenClient{}
	if err := r.Get(ctx, req.NamespacedName, instance); err != nil {
		return fmt.Errorf("loadInstance: failed to get MaskinportenClient: %w", err)
	}

	req.Instance = instance

	if instance.DeletionTimestamp.IsZero() {
		if !controllerutil.ContainsFinalizer(instance, maskinporten.FinalizerName) {
			req.Kind = RequestCreateKind
		} else {
			req.Kind = RequestUpdateKind
		}
	} else {
		req.Kind = RequestDeleteKind
	}

	return nil
}

// SetupWithManager sets up the controller with the Manager.
func (r *MaskinportenClientReconciler) SetupWithManager(mgr ctrl.Manager) error {
	if err := ctrl.NewControllerManagedBy(mgr).
		Named("maskinporten").
		For(&resourcesv1alpha1.MaskinportenClient{}).
		WithEventFilter(predicate.Or(
			predicate.GenerationChangedPredicate{},
			rotateAnnotationPredicate{},
		)).
		WithOptions(controller.Options{MaxConcurrentReconciles: goruntime.NumCPU() * 4}).
		Complete(telemetry.QuietOnCancel(r)); err != nil {
		return fmt.Errorf("complete Maskinporten controller builder: %w", err)
	}
	if err := mgr.Add(newRotationRolloutProcessor(r)); err != nil {
		return fmt.Errorf("add Maskinporten rotation rollout processor: %w", err)
	}
	if err := r.registerClientsMetric(); err != nil {
		return err
	}
	if err := r.registerEarliestKeyExpiryMetric(); err != nil {
		return err
	}
	return r.registerCredentialsExpiryMetric()
}

// ClientsMetric is the gauge of MaskinportenClients in the cluster by their Ready condition:
// ready, not_ready or unknown (no condition yet). Apps with a client that isn't ready can't get
// Maskinporten tokens.
const ClientsMetric = "altinn.operator.maskinporten.clients"

func (r *MaskinportenClientReconciler) registerClientsMetric() error {
	_, err := r.runtime.Meter().Int64ObservableGauge(
		ClientsMetric,
		metric.WithDescription("MaskinportenClients in the cluster by their Ready condition."),
		metric.WithInt64Callback(func(ctx context.Context, observer metric.Int64Observer) error {
			if !telemetry.IsLeader() {
				return nil
			}
			list := &resourcesv1alpha1.MaskinportenClientList{}
			if err := r.List(ctx, list); err != nil {
				// Not returned: a callback's error makes the reader drop the whole collection,
				// every other metric of the interval included.
				otel.Handle(fmt.Errorf("observe %s: list MaskinportenClients: %w", ClientsMetric, err))
				return nil
			}
			counts := map[string]int64{"ready": 0, "not_ready": 0, "unknown": 0}
			for i := range list.Items {
				counts[clientReadiness(&list.Items[i])]++
			}
			for state, count := range counts {
				observer.Observe(count, metric.WithAttributes(
					attribute.String("altinn.operator.maskinporten.client.state", state),
				))
			}
			return nil
		}),
	)
	if err != nil {
		return fmt.Errorf("register %s: %w", ClientsMetric, err)
	}
	return nil
}

// EarliestKeyExpiryMetric is the gauge of when the first app's active Maskinporten key in the cluster
// expires, in Unix seconds. The operator rotates keys well before they expire, so a key that comes close
// means rotation stopped for that app, whose Maskinporten tokens stop working when the key expires.
const EarliestKeyExpiryMetric = "altinn.operator.maskinporten.active_key.earliest_expiry"

func (r *MaskinportenClientReconciler) registerEarliestKeyExpiryMetric() error {
	_, err := r.runtime.Meter().Int64ObservableGauge(
		EarliestKeyExpiryMetric,
		metric.WithUnit("s"),
		metric.WithDescription("When the first app's active Maskinporten key expires, in Unix seconds."),
		metric.WithInt64Callback(func(ctx context.Context, observer metric.Int64Observer) error {
			if !telemetry.IsLeader() {
				return nil
			}
			list := &resourcesv1alpha1.MaskinportenClientList{}
			if err := r.List(ctx, list); err != nil {
				// Not returned, as in the clients metric.
				otel.Handle(fmt.Errorf("observe %s: list MaskinportenClients: %w", EarliestKeyExpiryMetric, err))
				return nil
			}
			if earliest, ok := earliestKeyExpiry(list.Items); ok {
				observer.Observe(earliest.Unix())
			}
			return nil
		}),
	)
	if err != nil {
		return fmt.Errorf("register %s: %w", EarliestKeyExpiryMetric, err)
	}
	return nil
}

// CredentialsExpiryMetric is the gauge of when the operator's own Maskinporten key expires, in Unix seconds.
// The key is shared by the environment's operators and renewed by hand (docs/maintenance.md). Once it expires,
// no operator in the environment can create, update or rotate apps' clients.
const CredentialsExpiryMetric = "altinn.operator.maskinporten.credentials.expiry"

func (r *MaskinportenClientReconciler) registerCredentialsExpiryMetric() error {
	_, err := r.runtime.Meter().Int64ObservableGauge(
		CredentialsExpiryMetric,
		metric.WithUnit("s"),
		metric.WithDescription("When the operator's own Maskinporten key expires, in Unix seconds."),
		metric.WithInt64Callback(func(_ context.Context, observer metric.Int64Observer) error {
			if !telemetry.IsLeader() {
				return nil
			}
			expiry, ok, err := credentialsExpiry(r.runtime.GetConfigMonitor().Get().MaskinportenApi.Jwk)
			if err != nil {
				// Not returned, as in the clients metric.
				otel.Handle(fmt.Errorf("observe %s: %w", CredentialsExpiryMetric, err))
				return nil
			}
			if ok {
				observer.Observe(expiry.Unix())
			}
			return nil
		}),
	)
	if err != nil {
		return fmt.Errorf("register %s: %w", CredentialsExpiryMetric, err)
	}
	return nil
}

// credentialsExpiry is when the operator's configured JWK expires. A key without a certificate or exp field has
// no known expiry.
func credentialsExpiry(jwkJSON string) (time.Time, bool, error) {
	jwk := crypto.Jwk{}
	if err := json.Unmarshal([]byte(jwkJSON), &jwk); err != nil {
		return time.Time{}, false, fmt.Errorf("parse the configured Maskinporten JWK: %w", err)
	}
	expiry, ok := jwk.Expiry()
	return expiry, ok, nil
}

// earliestKeyExpiry is the earliest expiry of the clients' active keys. Clients being deleted, and clients
// whose secret has no key yet, have no key to keep valid.
func earliestKeyExpiry(clients []resourcesv1alpha1.MaskinportenClient) (time.Time, bool) {
	var earliest time.Time
	for i := range clients {
		mpClient := &clients[i]
		if !mpClient.DeletionTimestamp.IsZero() || mpClient.Status.ActiveKeyExpiresAt == nil {
			continue
		}
		if expiresAt := mpClient.Status.ActiveKeyExpiresAt.Time; earliest.IsZero() || expiresAt.Before(earliest) {
			earliest = expiresAt
		}
	}
	return earliest, !earliest.IsZero()
}

func clientReadiness(instance *resourcesv1alpha1.MaskinportenClient) string {
	ready := apimeta.FindStatusCondition(instance.Status.Conditions, maskinporten.ConditionTypeReady)
	switch {
	case ready == nil || ready.Status == metav1.ConditionUnknown:
		return "unknown"
	case ready.Status == metav1.ConditionTrue:
		return "ready"
	default:
		return "not_ready"
	}
}

// rotateAnnotationPredicate triggers reconciliation when the rotate-jwk annotation is added.
type rotateAnnotationPredicate struct{}

func (rotateAnnotationPredicate) Create(_ event.CreateEvent) bool {
	return false // handled by GenerationChangedPredicate
}

func (rotateAnnotationPredicate) Delete(_ event.DeleteEvent) bool {
	return false // handled by GenerationChangedPredicate
}

func (rotateAnnotationPredicate) Update(e event.UpdateEvent) bool {
	if e.ObjectOld == nil || e.ObjectNew == nil {
		return false
	}
	oldAnnotation := e.ObjectOld.GetAnnotations()[maskinporten.AnnotationRotateJwk]
	newAnnotation := e.ObjectNew.GetAnnotations()[maskinporten.AnnotationRotateJwk]
	// Trigger when annotation is added with value "true"
	return oldAnnotation != "true" && newAnnotation == "true"
}

func (rotateAnnotationPredicate) Generic(_ event.GenericEvent) bool {
	return false
}
