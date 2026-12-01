//nolint:cyclop,funlen,gocognit,gocritic,gocyclo,gosec,govet,nestif,predeclared // Production controller behavior is kept close to the pre-refactor implementation; suppress controller-local lint findings rather than riskier rewrites.
package maskinporten

import (
	"context"
	"errors"
	"fmt"
	"math/rand/v2"
	"reflect"
	"strings"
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
	"go.opentelemetry.io/otel/trace"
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
	errUnexpectedSecretType       = errors.New("unexpected secret type")
	errDeletionIdentityRequired   = errors.New("refusing deletion without client identity")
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

	currentState, err := r.fetchCurrentState(ctx, req)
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
		r.updateStatusWithError(ctx, err, "fetch_current_state", "fetchCurrentState failed", instance, nil)
		return ctrl.Result{}, err
	}

	executedCommands, err := r.reconcile(ctx, configValue, currentState)
	if err != nil {
		r.updateStatusWithError(ctx, err, "reconcile", "reconcile failed", instance, executedCommands)
		return ctrl.Result{}, err
	}

	if req.Kind != RequestDeleteKind {
		syncCredentialStatus(instance, currentState.Secret.Content)
	}

	if len(executedCommands) == 0 {
		logger.Info("No actions taken")
		reason := "NoActionsNeeded"
		message := "No actions needed"
		if req.Kind == RequestDeleteKind {
			message = "No actions needed during deletion"
		}
		err = r.updateStatus(ctx, instance, reason, message, executedCommands)
		if err != nil {
			commontelemetry.SetError(span, "update_status", err)
			logger.Error(err, "Failed to update MaskinportenClient status")
			return ctrl.Result{}, err
		}
		// Only now: the SDK ignores an error status set after Ok.
		span.SetStatus(codes.Ok, "reconciled successfully")
		if req.Kind == RequestDeleteKind {
			return ctrl.Result{}, nil
		}
		// Requeue even when nothing changed. The event filter drops the informer's periodic resyncs,
		// so this is what keeps checking for key rotation and for changes in Maskinporten.
		return ctrl.Result{RequeueAfter: r.getRequeueAfter(configValue)}, nil
	}

	// After RemoveFinalizer, the object is deleted and we can't update status
	if executedCommands.FinalizerRemoved() {
		logger.Info("Object deleted, skipping status update")
		span.SetStatus(codes.Ok, "object deleted")
		return ctrl.Result{}, nil
	}

	reason := "Reconciled"
	message := fmt.Sprintf("Reconciled %d resources", len(executedCommands))
	err = r.updateStatus(ctx, instance, reason, message, executedCommands)
	if err != nil {
		commontelemetry.SetError(span, "update_status", err)
		logger.Error(err, "Failed to update MaskinportenClient status")
		return ctrl.Result{}, err
	}

	logger.Info("Reconciled MaskinportenClient")

	span.SetStatus(codes.Ok, "reconciled successfully")
	return ctrl.Result{RequeueAfter: r.getRequeueAfter(configValue)}, nil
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

const maxActionHistorySize = 10

func (r *MaskinportenClientReconciler) updateStatus(
	ctx context.Context,
	instance *resourcesv1alpha1.MaskinportenClient,
	readyReason string,
	readyMessage string,
	results maskinporten.CommandResultList,
) error {
	ctx, span := r.runtime.Tracer().Start(ctx, "maskinporten.updateStatus")
	defer span.End()

	logger := log.FromContext(ctx)

	timestamp := metav1.Now()
	instance.Status.LastSynced = &timestamp
	instance.Status.ObservedGeneration = instance.GetGeneration()

	// Map CommandResultList to ActionHistory
	if len(results) > 0 {
		var traceId string
		if sc := trace.SpanFromContext(ctx).SpanContext(); sc.HasTraceID() {
			traceId = sc.TraceID().String()
		}
		newRecords := mapCommandResultsToActionRecords(results, traceId)
		instance.Status.ActionHistory = append(instance.Status.ActionHistory, newRecords...)
		if len(instance.Status.ActionHistory) > maxActionHistorySize {
			instance.Status.ActionHistory = instance.Status.ActionHistory[len(instance.Status.ActionHistory)-maxActionHistorySize:]
		}
	}

	isDeleting := instance.DeletionTimestamp != nil

	for _, cmdResult := range results {
		switch result := cmdResult.Result.(type) {
		case *maskinporten.CreateClientInApiCommandResult:
			if result.Err == nil {
				instance.Status.ClientId = result.ClientId
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               maskinporten.ConditionTypeClientRegistered,
					Status:             metav1.ConditionTrue,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Created",
					Message:            "Client created with ID " + result.ClientId,
				})
			}
		case *maskinporten.UpdateClientInApiCommandResult:
			if result.Err == nil {
				instance.Status.ClientId = result.ClientId
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               maskinporten.ConditionTypeClientRegistered,
					Status:             metav1.ConditionTrue,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Updated",
					Message:            "Client updated: " + result.ClientId,
				})
			}
		case *maskinporten.DeleteClientInApiCommandResult:
			if result.Err == nil {
				// Keep ClientId during deletion retries so we can continue proving API absence
				// if RemoveFinalizer fails after client deletion.
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               maskinporten.ConditionTypeClientRegistered,
					Status:             metav1.ConditionFalse,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Deleted",
					Message:            "Client deleted from Maskinporten API",
				})
			}
		case *maskinporten.UpdateSecretContentCommandResult:
			if result.Err == nil {
				instance.Status.ClientId = result.ClientId
				instance.Status.Authority = result.Authority
				instance.Status.KeyIds = result.KeyIds
				markRotationRestartPending(instance, result.RotationFingerprint, cmdResult.Timestamp.UTC())
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               maskinporten.ConditionTypeSecretSynced,
					Status:             metav1.ConditionTrue,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Updated",
					Message:            fmt.Sprintf("Secret updated with %d keys", len(result.KeyIds)),
				})
			}
		case *maskinporten.DeleteSecretContentCommandResult:
			if result.Err == nil {
				instance.Status.Authority = ""
				instance.Status.KeyIds = nil
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               maskinporten.ConditionTypeSecretSynced,
					Status:             metav1.ConditionFalse,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Deleted",
					Message:            "Secret content removed",
				})
			}
		}
	}

	if isDeleting {
		apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
			Type:               maskinporten.ConditionTypeDeleting,
			Status:             metav1.ConditionTrue,
			ObservedGeneration: instance.GetGeneration(),
			Reason:             readyReason,
			Message:            readyMessage,
		})
	}

	apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
		Type:               maskinporten.ConditionTypeReady,
		Status:             metav1.ConditionTrue,
		ObservedGeneration: instance.GetGeneration(),
		Reason:             readyReason,
		Message:            readyMessage,
	})

	err := r.Status().Update(ctx, instance)

	if err != nil {
		commontelemetry.SetError(span, "update_status", err)
		logger.Error(err, "Failed to update MaskinportenClient status")
	}

	if err != nil {
		return fmt.Errorf("update status: %w", err)
	}
	return nil
}

func markRotationRestartPending(
	instance *resourcesv1alpha1.MaskinportenClient,
	fingerprint string,
	detectedAt time.Time,
) {
	if fingerprint == "" || fingerprint == instance.Status.LastSecretRotationRestartedFingerprint {
		return
	}
	timestamp := metav1.NewTime(detectedAt.UTC())
	instance.Status.PendingSecretRotationFingerprint = fingerprint
	instance.Status.PendingSecretRotationDetectedAt = &timestamp
	apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
		Type:               maskinporten.ConditionTypeRotationRestart,
		Status:             metav1.ConditionTrue,
		ObservedGeneration: instance.GetGeneration(),
		Reason:             "PendingCompatibilityRollout",
		Message:            "Maskinporten secret rotation is pending an app Deployment rollout for compatibility",
	})
}

func (r *MaskinportenClientReconciler) updateStatusWithError(
	ctx context.Context,
	origError error,
	errorType string,
	msg string,
	instance *resourcesv1alpha1.MaskinportenClient,
	results maskinporten.CommandResultList,
) {
	origSpan := trace.SpanFromContext(ctx)
	logger := log.FromContext(ctx)
	logger.Error(origError, "Reconciliation of MaskinportenClient failed", "failure", msg)

	commontelemetry.SetError(origSpan, errorType, origError)

	timestamp := metav1.Now()
	instance.Status.LastSynced = &timestamp
	instance.Status.ObservedGeneration = instance.GetGeneration()

	// Map CommandResultList to ActionHistory (includes failed commands)
	if len(results) > 0 {
		var traceId string
		if sc := origSpan.SpanContext(); sc.HasTraceID() {
			traceId = sc.TraceID().String()
		}
		newRecords := mapCommandResultsToActionRecords(results, traceId)
		instance.Status.ActionHistory = append(instance.Status.ActionHistory, newRecords...)
		if len(instance.Status.ActionHistory) > maxActionHistorySize {
			instance.Status.ActionHistory = instance.Status.ActionHistory[len(instance.Status.ActionHistory)-maxActionHistorySize:]
		}
	}

	apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
		Type:               maskinporten.ConditionTypeReady,
		Status:             metav1.ConditionFalse,
		ObservedGeneration: instance.GetGeneration(),
		Reason:             "Error",
		Message:            fmt.Sprintf("%s: %v", msg, origError),
	})

	if err := r.Status().Update(ctx, instance); err != nil {
		logger.Error(err, "Failed to update MaskinportenClient error status")
	}
}

func mapCommandResultsToActionRecords(
	results maskinporten.CommandResultList,
	traceId string,
) []resourcesv1alpha1.ActionRecord {
	records := make([]resourcesv1alpha1.ActionRecord, len(results))
	for i, cmdResult := range results {
		record := resourcesv1alpha1.ActionRecord{
			Command:   reflect.ValueOf(cmdResult.Command).Elem().Type().Name(),
			Timestamp: metav1.NewTime(cmdResult.Timestamp),
			TraceId:   traceId,
		}

		const skipped = "skipped"
		const failed = "failed"
		const created = "created"
		const updated = "updated"
		const deleted = "deleted"
		const cleared = "cleared"
		const removed = "removed"
		const added = "added"
		const synced = "synced"

		switch result := cmdResult.Result.(type) {
		case *maskinporten.CreateClientInApiCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = created
				record.Details = fmt.Sprintf("clientId: %s, scopes: %d", result.ClientId, result.Scopes)
			}
		case *maskinporten.UpdateClientInApiCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = updated
				record.Details = fmt.Sprintf("scopes: %d, jwks: %t", result.Scopes, result.HasJwks)
			}
		case *maskinporten.UpdateSecretContentCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = synced
				record.Details = fmt.Sprintf("keys: %d", len(result.KeyIds))
			}
		case *maskinporten.DeleteClientInApiCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = deleted
				record.Details = "clientId: " + result.ClientId
			}
		case *maskinporten.DeleteSecretContentCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = cleared
			}
		case *maskinporten.RemoveRotateAnnotationCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = removed
			}
		case *maskinporten.AddFinalizerCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = added
			}
		case *maskinporten.RemoveFinalizerCommandResult:
			if errors.Is(result.Err, maskinporten.ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = removed
			}
		}

		records[i] = record
	}
	return records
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

func (r *MaskinportenClientReconciler) fetchCurrentState(
	ctx context.Context,
	req *maskinportenClientRequest,
) (*maskinporten.ClientState, error) {
	ctx, span := r.runtime.Tracer().Start(ctx, "maskinporten.fetchCurrentState")
	defer span.End()

	logger := log.FromContext(ctx)

	apiClient := r.runtime.GetMaskinportenApiClient()

	var secrets corev1.SecretList
	err := r.List(ctx, &secrets, client.InNamespace(req.Namespace), client.MatchingLabels{"app": req.AppLabel})
	if err != nil {
		return nil, fmt.Errorf("fetchCurrentState: failed to list secrets: %w", err)
	}
	if len(secrets.Items) > 1 {
		return nil, fmt.Errorf("%w: %d", errUnexpectedSecretCount, len(secrets.Items))
	}

	var secret *corev1.Secret
	if len(secrets.Items) == 1 {
		secret = &secrets.Items[0]
		if secret.Type != corev1.SecretTypeOpaque {
			return nil, fmt.Errorf("%w: %s (expected Opaque)", errUnexpectedSecretType, secret.Type)
		}
	}

	var mpClient *maskinporten.ClientResponse
	var jwks *crypto.Jwks
	var secretStateContent *maskinporten.SecretStateContent
	statusClientId := strings.TrimSpace(req.Instance.Status.ClientId)

	if secret != nil {
		secretStateContent, err = maskinporten.DeserializeSecretStateContent(secret)
		if err != nil {
			return nil, fmt.Errorf("fetchCurrentState: error getting secret state: %w", err)
		}
	}

	if secretStateContent != nil && secretStateContent.ClientId != "" {
		mpClient, jwks, err = apiClient.GetClient(ctx, secretStateContent.ClientId)
		if err != nil {
			if req.Kind == RequestDeleteKind && errors.Is(err, maskinporten.ErrClientNotFound) {
				// During deletion, if the client is already gone, we can ignore this error
				// But we log a warning so that we have a record of it
				logger.Info(
					"Client not found in Maskinporten API during deletion, continuing...",
					"clientId",
					secretStateContent.ClientId,
				)
			} else {
				// A client deleted in the self-service portal ends up here. See docs/maintenance.md.
				return nil, fmt.Errorf("fetchCurrentState: error getting client: %w", err)
			}
		}
	} else {
		if req.Kind == RequestDeleteKind && statusClientId != "" {
			mpClient, jwks, err = apiClient.GetClient(ctx, statusClientId)
			if err != nil {
				if errors.Is(err, maskinporten.ErrClientNotFound) {
					logger.Info(
						"Client from status not found in Maskinporten API during deletion, continuing...",
						"clientId",
						statusClientId,
					)
				} else {
					return nil, fmt.Errorf("fetchCurrentState: error getting client from status: %w", err)
				}
			}
		}

		// If the secret state isn't updated, we still try to find a matching client in the API
		// In a previous iteration, we may have succeeded in creating the client in the API,
		// but failed to update the secret state content.
		if mpClient == nil {
			allClients, err := apiClient.GetAllClients(ctx)
			if err != nil {
				return nil, fmt.Errorf("fetchCurrentState: error getting all clients: %w", err)
			}

			clientName := maskinporten.GetFullClientName(r.runtime.GetOperatorContext(), req.AppId)
			match, err := maskinporten.FindClientByName(allClients, clientName, statusClientId)
			if err != nil {
				if req.Kind != RequestDeleteKind || !errors.Is(err, maskinporten.ErrDuplicateClientName) {
					return nil, fmt.Errorf("fetchCurrentState: %w", err)
				}
				// Don't block deletion on duplicates: delete the first, and log the others for cleanup.
				logger.Info(
					"Several Maskinporten clients have the app's name, deleting the first",
					"error",
					err.Error(),
				)
			}
			if match != nil {
				logger.Info("Found preexisting matching client in Maskinporten API", "clientId", match.ClientId)
				mpClient, jwks, err = apiClient.GetClient(ctx, match.ClientId)
				if err != nil {
					return nil, fmt.Errorf("fetchCurrentState: error getting client: %w", err)
				}
			}
		}
	}

	if req.Kind == RequestDeleteKind && mpClient == nil {
		if shouldRequireClientIdentityForDeletion(req.Instance) &&
			!hasAuthoritativeClientIdentity(secretStateContent, statusClientId) {
			return nil, fmt.Errorf(
				"%w: %s/%s without client identity; both secret and status are missing clientId",
				errDeletionIdentityRequired,
				req.Namespace,
				req.Name,
			)
		}
	}

	if secretStateContent != nil && secretStateContent.ClientId == "" && req.Kind != RequestDeleteKind {
		// Settings without a client ID weren't written by the operator and can't be used.
		// Treat them as missing, so new ones are written. During deletion they are kept, so they're removed.
		logger.Info("Secret has Maskinporten settings without a client ID, replacing them")
		secretStateContent = nil
	}

	clientState, err := maskinporten.NewClientState(req.Instance, mpClient, jwks, secret, secretStateContent)
	if err != nil {
		return nil, fmt.Errorf("fetchCurrentState: error creating client state domain model: %w", err)
	}

	return clientState, nil
}

// syncCredentialStatus sets the status fields that describe the app's credentials from the secret,
// so they stay right when an earlier reconcile changed the secret but failed to write status.
// Command results applied by updateStatus take precedence.
func syncCredentialStatus(instance *resourcesv1alpha1.MaskinportenClient, content *maskinporten.SecretStateContent) {
	if content == nil || content.ClientId == "" {
		return
	}
	instance.Status.ClientId = content.ClientId
	instance.Status.Authority = content.Authority
	var keyIds []string
	if content.Jwks != nil {
		keyIds = make([]string, len(content.Jwks.Keys))
		for i, key := range content.Jwks.Keys {
			keyIds[i] = key.KeyID()
		}
	}
	instance.Status.KeyIds = keyIds
}

func hasAuthoritativeClientIdentity(secretStateContent *maskinporten.SecretStateContent, statusClientId string) bool {
	return (secretStateContent != nil && strings.TrimSpace(secretStateContent.ClientId) != "") ||
		strings.TrimSpace(statusClientId) != ""
}

func shouldRequireClientIdentityForDeletion(instance *resourcesv1alpha1.MaskinportenClient) bool {
	condition := apimeta.FindStatusCondition(instance.Status.Conditions, maskinporten.ConditionTypeClientRegistered)
	return condition != nil && condition.Status == metav1.ConditionTrue
}

//nolint:maintidx // Existing production reconciliation flow is intentionally kept together; this change only annotates one command path.
func (r *MaskinportenClientReconciler) reconcile(
	ctx context.Context,
	configValue *config.Config,
	currentState *maskinporten.ClientState,
) (maskinporten.CommandResultList, error) {
	ctx, span := r.runtime.Tracer().Start(ctx, "maskinporten.reconcile")
	defer span.End()

	operatorCtx := r.runtime.GetOperatorContext()
	cryptoService := r.runtime.GetCrypto()
	clock := r.runtime.GetClock()

	commands, err := currentState.Reconcile(operatorCtx, configValue, cryptoService, clock)
	if err != nil {
		return nil, fmt.Errorf("reconcile: error generating reconciliation commands: %w", err)
	}

	builders := make([]*maskinporten.CommandResultBuilder, len(commands))
	apiClient := r.runtime.GetMaskinportenApiClient()

	var firstErr error
	for i := range commands {
		cmd := &commands[i]
		assert.That(cmd.Data != nil, "Command.Data must be non-nil")

		builders[i] = maskinporten.NewCommandResultBuilder(cmd.Data, clock.Now())

		// If a previous command failed, mark remaining as skipped
		if firstErr != nil {
			setSkippedResult(builders[i], cmd.Data)
			continue
		}

		switch data := cmd.Data.(type) {
		case *maskinporten.CreateClientInApiCommand:
			scopes := 0
			if data.Api.Req != nil {
				scopes = len(data.Api.Req.Scopes)
			}
			resp, err := apiClient.CreateClient(ctx, data.Api.Req, data.Api.Jwks)
			if err != nil {
				builders[i].WithCreateClientInApiResult(&maskinporten.CreateClientInApiCommandResult{Err: err})
				firstErr = err
				continue
			}
			if err = cmd.Callback(&maskinporten.CreateClientInApiCommandResponse{Resp: resp}); err != nil {
				builders[i].WithCreateClientInApiResult(&maskinporten.CreateClientInApiCommandResult{Err: err})
				firstErr = err
				continue
			}
			builders[i].WithCreateClientInApiResult(&maskinporten.CreateClientInApiCommandResult{
				ClientId: data.Api.ClientId,
				Scopes:   scopes,
			})

		case *maskinporten.UpdateClientInApiCommand:
			scopes := 0
			if data.Api.Req != nil {
				scopes = len(data.Api.Req.Scopes)
				updateReq := maskinporten.ConvertAddRequestToUpdateRequest(data.Api.Req)
				if _, err := apiClient.UpdateClient(ctx, data.Api.ClientId, updateReq); err != nil {
					builders[i].WithUpdateClientInApiResult(&maskinporten.UpdateClientInApiCommandResult{Err: err})
					firstErr = err
					continue
				}
			}
			if data.Api.Jwks != nil {
				if err := apiClient.CreateClientJwks(ctx, data.Api.ClientId, data.Api.Jwks); err != nil {
					builders[i].WithUpdateClientInApiResult(&maskinporten.UpdateClientInApiCommandResult{Err: err})
					firstErr = err
					continue
				}
			}
			builders[i].WithUpdateClientInApiResult(&maskinporten.UpdateClientInApiCommandResult{
				ClientId: data.Api.ClientId,
				Scopes:   scopes,
				HasJwks:  data.Api.Jwks != nil,
			})

		case *maskinporten.UpdateSecretContentCommand:
			assert.That(
				data.SecretContent.ClientId != "",
				"UpdateSecretContentCommand should always have client ID",
			)
			assert.That(
				currentState.Secret.Manifest != nil,
				"Secret.Manifest must exist for UpdateSecretContentCommand",
			)
			err := r.updateSecretWithRetry(ctx, currentState.Secret.Manifest, func(s *corev1.Secret) error {
				if data.RotationFingerprint != "" {
					if s.Annotations == nil {
						s.Annotations = map[string]string{}
					}
					s.Annotations[maskinporten.AnnotationSecretVersion] = data.RotationFingerprint
					s.Annotations[maskinporten.AnnotationSecretRotatedAt] = clock.Now().UTC().Format(time.RFC3339)
				}
				return data.SecretContent.SerializeTo(s)
			}, false)
			if err != nil {
				builders[i].WithUpdateSecretContentResult(&maskinporten.UpdateSecretContentCommandResult{Err: err})
				firstErr = err
				continue
			}
			var keyIds []string
			if data.SecretContent.Jwks != nil {
				keyIds = make([]string, len(data.SecretContent.Jwks.Keys))
				for j, key := range data.SecretContent.Jwks.Keys {
					keyIds[j] = key.KeyID()
				}
			}
			builders[i].WithUpdateSecretContentResult(&maskinporten.UpdateSecretContentCommandResult{
				ClientId:            data.SecretContent.ClientId,
				Authority:           data.SecretContent.Authority,
				KeyIds:              keyIds,
				RotationFingerprint: data.RotationFingerprint,
			})

		case *maskinporten.DeleteClientInApiCommand:
			if err := apiClient.DeleteClient(ctx, data.ClientId); err != nil {
				builders[i].WithDeleteClientInApiResult(&maskinporten.DeleteClientInApiCommandResult{
					ClientId: data.ClientId,
					Err:      err,
				})
				firstErr = err
				continue
			}
			builders[i].WithDeleteClientInApiResult(&maskinporten.DeleteClientInApiCommandResult{
				ClientId: data.ClientId,
			})

		case *maskinporten.DeleteSecretContentCommand:
			assert.That(
				currentState.Secret.Manifest != nil,
				"Secret.Manifest must exist for DeleteSecretContentCommand",
			)
			err := r.updateSecretWithRetry(ctx, currentState.Secret.Manifest, func(s *corev1.Secret) error {
				maskinporten.DeleteSecretStateContent(s)
				return nil
			}, true)
			if err != nil {
				builders[i].WithDeleteSecretContentResult(&maskinporten.DeleteSecretContentCommandResult{Err: err})
				firstErr = err
				continue
			}
			builders[i].WithDeleteSecretContentResult(&maskinporten.DeleteSecretContentCommandResult{})

		case *maskinporten.RemoveRotateAnnotationCommand:
			rvBefore := currentState.Crd.ResourceVersion
			delete(currentState.Crd.Annotations, maskinporten.AnnotationRotateJwk)
			if err := r.Update(ctx, currentState.Crd); err != nil {
				builders[i].WithRemoveRotateAnnotationResult(
					&maskinporten.RemoveRotateAnnotationCommandResult{Err: err},
				)
				firstErr = err
				continue
			}
			assert.That(currentState.Crd.ResourceVersion != rvBefore, "Update must change ResourceVersion in-place")
			builders[i].WithRemoveRotateAnnotationResult(&maskinporten.RemoveRotateAnnotationCommandResult{})

		case *maskinporten.AddFinalizerCommand:
			rvBefore := currentState.Crd.ResourceVersion
			added := controllerutil.AddFinalizer(currentState.Crd, maskinporten.FinalizerName)
			assert.That(added, "finalizer should be added")
			if err := r.Update(ctx, currentState.Crd); err != nil {
				builders[i].WithAddFinalizerResult(&maskinporten.AddFinalizerCommandResult{Err: err})
				firstErr = err
				continue
			}
			assert.That(currentState.Crd.ResourceVersion != rvBefore, "Update must change ResourceVersion in-place")
			builders[i].WithAddFinalizerResult(&maskinporten.AddFinalizerCommandResult{})

		case *maskinporten.RemoveFinalizerCommand:
			removed := controllerutil.RemoveFinalizer(currentState.Crd, maskinporten.FinalizerName)
			assert.That(removed, "finalizer should be removed")
			if err := r.Update(ctx, currentState.Crd); err != nil {
				builders[i].WithRemoveFinalizerResult(&maskinporten.RemoveFinalizerCommandResult{Err: err})
				firstErr = err
				continue
			}
			// No ResourceVersion assert here - object may be deleted immediately after removing last finalizer
			builders[i].WithRemoveFinalizerResult(&maskinporten.RemoveFinalizerCommandResult{})

		default:
			assert.That(false, "unhandled command", "type", reflect.TypeOf(cmd.Data).Name())
		}
	}

	results := make(maskinporten.CommandResultList, len(builders))
	for i, b := range builders {
		results[i] = b.Build()
	}

	return results, firstErr
}

func setSkippedResult(b *maskinporten.CommandResultBuilder, data any) {
	switch data.(type) {
	case *maskinporten.CreateClientInApiCommand:
		b.WithCreateClientInApiResult(&maskinporten.CreateClientInApiCommandResult{Err: maskinporten.ErrSkipped})
	case *maskinporten.UpdateClientInApiCommand:
		b.WithUpdateClientInApiResult(&maskinporten.UpdateClientInApiCommandResult{Err: maskinporten.ErrSkipped})
	case *maskinporten.UpdateSecretContentCommand:
		b.WithUpdateSecretContentResult(&maskinporten.UpdateSecretContentCommandResult{Err: maskinporten.ErrSkipped})
	case *maskinporten.DeleteClientInApiCommand:
		b.WithDeleteClientInApiResult(&maskinporten.DeleteClientInApiCommandResult{Err: maskinporten.ErrSkipped})
	case *maskinporten.DeleteSecretContentCommand:
		b.WithDeleteSecretContentResult(&maskinporten.DeleteSecretContentCommandResult{Err: maskinporten.ErrSkipped})
	case *maskinporten.RemoveRotateAnnotationCommand:
		b.WithRemoveRotateAnnotationResult(
			&maskinporten.RemoveRotateAnnotationCommandResult{Err: maskinporten.ErrSkipped},
		)
	case *maskinporten.AddFinalizerCommand:
		b.WithAddFinalizerResult(&maskinporten.AddFinalizerCommandResult{Err: maskinporten.ErrSkipped})
	case *maskinporten.RemoveFinalizerCommand:
		b.WithRemoveFinalizerResult(&maskinporten.RemoveFinalizerCommandResult{Err: maskinporten.ErrSkipped})
	default:
		assert.That(false, "unhandled command", "type", reflect.TypeOf(data).Name())
	}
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
	return r.registerClientsMetric()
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
