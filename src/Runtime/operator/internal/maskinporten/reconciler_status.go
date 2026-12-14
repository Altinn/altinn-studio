//nolint:cyclop,funlen,gocognit,gocritic,gocyclo // The status mapping switches read best flat.
package maskinporten

import (
	"context"
	"errors"
	"fmt"
	"reflect"
	"time"

	"go.opentelemetry.io/otel/trace"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/log"

	commontelemetry "altinn.studio/common/telemetry"
	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
)

const maxActionHistorySize = 10

func (r *Reconciler) updateStatus(
	ctx context.Context,
	instance *resourcesv1alpha1.MaskinportenClient,
	readyReason string,
	readyMessage string,
	results CommandResultList,
) error {
	ctx, span := r.tracer.Start(ctx, "maskinporten.updateStatus")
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

	applyCommandResults(instance, results)

	if isDeleting {
		apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
			Type:               ConditionTypeDeleting,
			Status:             metav1.ConditionTrue,
			ObservedGeneration: instance.GetGeneration(),
			Reason:             readyReason,
			Message:            readyMessage,
		})
	}

	apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
		Type:               ConditionTypeReady,
		Status:             metav1.ConditionTrue,
		ObservedGeneration: instance.GetGeneration(),
		Reason:             readyReason,
		Message:            readyMessage,
	})

	err := r.effects.WriteStatus(ctx, instance)

	if err != nil {
		commontelemetry.SetError(span, "update_status", err)
		logger.Error(err, "Failed to update MaskinportenClient status")
	}

	if err != nil {
		return fmt.Errorf("update status: %w", err)
	}
	return nil
}

// applyCommandResults records in status what the commands that succeeded did.
func applyCommandResults(instance *resourcesv1alpha1.MaskinportenClient, results CommandResultList) {
	for _, cmdResult := range results {
		switch result := cmdResult.Result.(type) {
		case *CreateClientInApiCommandResult:
			if result.Err == nil {
				instance.Status.ClientId = result.ClientId
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               ConditionTypeClientRegistered,
					Status:             metav1.ConditionTrue,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Created",
					Message:            "Client created with ID " + result.ClientId,
				})
			}
		case *UpdateClientInApiCommandResult:
			if result.Err == nil {
				instance.Status.ClientId = result.ClientId
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               ConditionTypeClientRegistered,
					Status:             metav1.ConditionTrue,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Updated",
					Message:            "Client updated: " + result.ClientId,
				})
			}
		case *DeleteClientInApiCommandResult:
			// Outside deletion, the deleted clients are duplicates, not the app's.
			if result.Err == nil && !instance.DeletionTimestamp.IsZero() {
				// Keep ClientId during deletion retries so we can continue proving API absence
				// if RemoveFinalizer fails after client deletion.
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               ConditionTypeClientRegistered,
					Status:             metav1.ConditionFalse,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Deleted",
					Message:            "Client deleted from Maskinporten API",
				})
			}
		case *UpdateSecretContentCommandResult:
			if result.Err == nil {
				instance.Status.ClientId = result.ClientId
				instance.Status.Authority = result.Authority
				instance.Status.KeyIds = result.KeyIds
				instance.Status.ActiveKeyExpiresAt = result.ActiveKeyExpiresAt
				markRotationRestartPending(instance, result.RotationFingerprint, cmdResult.Timestamp.UTC())
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               ConditionTypeSecretSynced,
					Status:             metav1.ConditionTrue,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Updated",
					Message:            fmt.Sprintf("Secret updated with %d keys", len(result.KeyIds)),
				})
			}
		case *DeleteSecretContentCommandResult:
			if result.Err == nil {
				instance.Status.Authority = ""
				instance.Status.KeyIds = nil
				instance.Status.ActiveKeyExpiresAt = nil
				apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
					Type:               ConditionTypeSecretSynced,
					Status:             metav1.ConditionFalse,
					ObservedGeneration: instance.GetGeneration(),
					Reason:             "Deleted",
					Message:            "Secret content removed",
				})
			}
		}
	}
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
		Type:               ConditionTypeRotationRestart,
		Status:             metav1.ConditionTrue,
		ObservedGeneration: instance.GetGeneration(),
		Reason:             "PendingCompatibilityRollout",
		Message:            "Maskinporten secret rotation is pending an app Deployment rollout for compatibility",
	})
}

func (r *Reconciler) updateStatusWithError(
	ctx context.Context,
	origError error,
	msg string,
	instance *resourcesv1alpha1.MaskinportenClient,
	results CommandResultList,
) {
	logger := log.FromContext(ctx)
	logger.Error(origError, "Reconciliation of MaskinportenClient failed", "failure", msg)

	timestamp := metav1.Now()
	instance.Status.LastSynced = &timestamp
	instance.Status.ObservedGeneration = instance.GetGeneration()

	// Map CommandResultList to ActionHistory (includes failed commands)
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

	// The commands before the one that failed took effect.
	applyCommandResults(instance, results)

	apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
		Type:               ConditionTypeReady,
		Status:             metav1.ConditionFalse,
		ObservedGeneration: instance.GetGeneration(),
		Reason:             "Error",
		Message:            fmt.Sprintf("%s: %v", msg, origError),
	})

	if err := r.effects.WriteStatus(ctx, instance); err != nil {
		logger.Error(err, "Failed to update MaskinportenClient error status")
	}
}

func mapCommandResultsToActionRecords(
	results CommandResultList,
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
		case *CreateClientInApiCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = created
				record.Details = fmt.Sprintf("clientId: %s, scopes: %d", result.ClientId, result.Scopes)
			}
		case *UpdateClientInApiCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = updated
				record.Details = fmt.Sprintf("scopes: %d, jwks: %t", result.Scopes, result.HasJwks)
			}
		case *UpdateSecretContentCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = synced
				record.Details = fmt.Sprintf("keys: %d", len(result.KeyIds))
			}
		case *DeleteClientInApiCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = deleted
				record.Details = "clientId: " + result.ClientId
			}
		case *DeleteSecretContentCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = cleared
			}
		case *RemoveRotateAnnotationCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = removed
			}
		case *AddFinalizerCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
				record.Result = skipped
			} else if result.Err != nil {
				record.Result = failed
				record.Details = result.Err.Error()
			} else {
				record.Result = added
			}
		case *RemoveFinalizerCommandResult:
			if errors.Is(result.Err, ErrSkipped) {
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
