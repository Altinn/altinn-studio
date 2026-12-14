//nolint:cyclop,funlen,gocognit,gocyclo,govet,nestif // The reconcile flow and how it finds the app's client read best in one place.
package maskinporten

import (
	"context"
	"errors"
	"fmt"
	"reflect"
	"strings"

	"go.opentelemetry.io/otel/trace"
	corev1 "k8s.io/api/core/v1"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/log"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	"altinn.studio/operator/internal/assert"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/operatorcontext"
)

var errDeletionIdentityRequired = errors.New("refusing deletion without client identity")

// Effects is what the Reconciler needs from outside: reading the app's secret and its client in the
// self-service API, carrying out the commands ClientState.Reconcile emits, and writing status. The
// controller implements it with the Kubernetes client and HttpApiClient.
type Effects interface {
	// GetAppSecret returns the app's secret in the namespace, or nil if it doesn't exist yet.
	GetAppSecret(ctx context.Context, namespace string, appId string) (*corev1.Secret, error)
	GetAllClients(ctx context.Context) ([]ClientResponse, error)
	// GetClient returns the client with its public keys, or an error wrapping ErrClientNotFound.
	GetClient(ctx context.Context, clientId string) (*ClientResponse, *crypto.Jwks, error)
	// Apply carries out a command, decided from state. For a CreateClientInApiCommand it returns the
	// created client, and for other commands nil. A command that
	// writes the MaskinportenClient updates state.Crd in place, including its ResourceVersion, so that
	// the status write that follows doesn't conflict.
	Apply(ctx context.Context, state *ClientState, cmd *Command) (*ClientResponse, error)
	// WriteStatus writes the MaskinportenClient's status.
	WriteStatus(ctx context.Context, crd *resourcesv1alpha1.MaskinportenClient) error
}

// Reconciler reads the state of an app's Maskinporten client from the cluster and the self-service API,
// runs the commands ClientState.Reconcile decides on, and records the outcome in the MaskinportenClient's
// status. The controller adapts it to controller-runtime, and the lifecycle tests drive it against an
// in-memory world.
type Reconciler struct {
	effects Effects
	opCtx   *operatorcontext.Context
	crypto  *crypto.CryptoService
	clock   opclock.Clock
	tracer  trace.Tracer
}

func NewReconciler(
	effects Effects,
	opCtx *operatorcontext.Context,
	cryptoService *crypto.CryptoService,
	clock opclock.Clock,
	tracer trace.Tracer,
) *Reconciler {
	return &Reconciler{
		effects: effects,
		opCtx:   opCtx,
		crypto:  cryptoService,
		clock:   clock,
		tracer:  tracer,
	}
}

// Request identifies the MaskinportenClient to reconcile.
type Request struct {
	Instance *resourcesv1alpha1.MaskinportenClient
	AppId    string
}

func (r Request) deleting() bool {
	return !r.Instance.DeletionTimestamp.IsZero()
}

// ReconcileError is an error from Reconcile, with the error type the controller records on its span:
// fetch_current_state, reconcile or update_status.
type ReconcileError struct {
	Err  error
	Type string
}

func (e *ReconcileError) Error() string { return e.Err.Error() }

func (e *ReconcileError) Unwrap() error { return e.Err }

// Reconcile brings the app's client, secret and the MaskinportenClient's status in line with its spec.
// It returns a *MissingSecretError, without recording an error in status, when the app secret doesn't
// exist yet. Other errors are *ReconcileError.
func (r *Reconciler) Reconcile(ctx context.Context, configValue *config.Config, req Request) error {
	logger := log.FromContext(ctx)
	instance := req.Instance

	currentState, err := r.fetchState(ctx, req)
	if err != nil {
		if _, ok := errors.AsType[*MissingSecretError](err); ok {
			return err
		}
		if errors.Is(err, ErrClientNotFound) {
			// The client the app's settings name is gone, for example deleted in the self-service portal.
			apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
				Type:               ConditionTypeClientRegistered,
				Status:             metav1.ConditionFalse,
				ObservedGeneration: instance.GetGeneration(),
				Reason:             "NotFound",
				Message:            err.Error(),
			})
		}
		r.updateStatusWithError(ctx, err, "fetchCurrentState failed", instance, nil)
		return &ReconcileError{Type: "fetch_current_state", Err: err}
	}

	executedCommands, err := r.execute(ctx, configValue, currentState)
	if !req.deleting() {
		syncStatusFromState(instance, currentState)
	}
	if err != nil {
		r.updateStatusWithError(ctx, err, "reconcile failed", instance, executedCommands)
		return &ReconcileError{Type: "reconcile", Err: err}
	}

	if len(executedCommands) == 0 {
		logger.Info("No actions taken")
		reason := "NoActionsNeeded"
		message := "No actions needed"
		if req.deleting() {
			message = "No actions needed during deletion"
		}
		if err := r.updateStatus(ctx, instance, reason, message, executedCommands); err != nil {
			return &ReconcileError{Type: "update_status", Err: err}
		}
		return nil
	}

	// After RemoveFinalizer, the object is deleted and we can't update status
	if executedCommands.FinalizerRemoved() {
		logger.Info("Object deleted, skipping status update")
		return nil
	}

	reason := "Reconciled"
	message := fmt.Sprintf("Reconciled %d resources", len(executedCommands))
	if err := r.updateStatus(ctx, instance, reason, message, executedCommands); err != nil {
		return &ReconcileError{Type: "update_status", Err: err}
	}

	logger.Info("Reconciled MaskinportenClient")
	return nil
}

// fetchState reads the app's secret and finds the app's client in the self-service API.
func (r *Reconciler) fetchState(ctx context.Context, req Request) (*ClientState, error) {
	ctx, span := r.tracer.Start(ctx, "maskinporten.fetchCurrentState")
	defer span.End()

	logger := log.FromContext(ctx)
	deleting := req.deleting()
	namespace := req.Instance.Namespace

	secret, err := r.effects.GetAppSecret(ctx, namespace, req.AppId)
	if err != nil {
		return nil, fmt.Errorf("fetchCurrentState: %w", err)
	}

	var mpClient *ClientResponse
	var jwks *crypto.Jwks
	var secretStateContent *SecretStateContent
	var duplicateClientIds []string
	statusClientId := strings.TrimSpace(req.Instance.Status.ClientId)

	if secret != nil {
		secretStateContent, err = DeserializeSecretStateContent(secret)
		if err != nil {
			return nil, fmt.Errorf("fetchCurrentState: error getting secret state: %w", err)
		}
	}

	if secretStateContent != nil && secretStateContent.ClientId != "" {
		mpClient, jwks, err = r.effects.GetClient(ctx, secretStateContent.ClientId)
		if err != nil {
			if deleting && errors.Is(err, ErrClientNotFound) {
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
		if deleting && statusClientId != "" {
			mpClient, jwks, err = r.effects.GetClient(ctx, statusClientId)
			if err != nil {
				if errors.Is(err, ErrClientNotFound) {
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
			allClients, err := r.effects.GetAllClients(ctx)
			if err != nil {
				return nil, fmt.Errorf("fetchCurrentState: error getting all clients: %w", err)
			}

			clientName := GetFullClientName(r.opCtx, req.AppId)
			match, err := FindClientByName(allClients, clientName, statusClientId)
			if err != nil {
				if !deleting || !errors.Is(err, ErrDuplicateClientName) {
					return nil, fmt.Errorf("fetchCurrentState: %w", err)
				}
				// Don't block deletion on duplicates: delete the first, and log the others for cleanup.
				logger.Info(
					"Several Maskinporten clients have the app's name, deleting the first",
					"error",
					err.Error(),
				)
			}
			if match != nil && clientNamesUsingOldest[clientName] {
				for _, c := range allClients {
					if c.ClientName != nil && *c.ClientName == clientName && c.ClientId != match.ClientId {
						duplicateClientIds = append(duplicateClientIds, c.ClientId)
					}
				}
			}
			if match != nil {
				logger.Info("Found preexisting matching client in Maskinporten API", "clientId", match.ClientId)
				mpClient, jwks, err = r.effects.GetClient(ctx, match.ClientId)
				if err != nil {
					return nil, fmt.Errorf("fetchCurrentState: error getting client: %w", err)
				}
			}
		}
	}

	if deleting && mpClient == nil {
		if shouldRequireClientIdentityForDeletion(req.Instance) &&
			!hasAuthoritativeClientIdentity(secretStateContent, statusClientId) {
			return nil, fmt.Errorf(
				"%w: %s/%s without client identity; both secret and status are missing clientId",
				errDeletionIdentityRequired,
				namespace,
				req.Instance.Name,
			)
		}
	}

	if secretStateContent != nil && secretStateContent.ClientId == "" && !deleting {
		// Settings without a client ID weren't written by the operator and can't be used.
		// Treat them as missing, so new ones are written. During deletion they are kept, so they're removed.
		logger.Info("Secret has Maskinporten settings without a client ID, replacing them")
		secretStateContent = nil
	}

	clientState, err := NewClientState(req.Instance, mpClient, jwks, secret, secretStateContent)
	if err != nil {
		return nil, fmt.Errorf("fetchCurrentState: error creating client state domain model: %w", err)
	}
	clientState.DuplicateClientIds = duplicateClientIds

	return clientState, nil
}

// syncStatusFromState sets the status that describes the app's client and credentials from what the
// reconcile found, so it stays right when an earlier reconcile changed them but failed to write status.
// Command results applied by updateStatus take precedence.
func syncStatusFromState(instance *resourcesv1alpha1.MaskinportenClient, state *ClientState) {
	if state.Api != nil {
		if !apimeta.IsStatusConditionTrue(instance.Status.Conditions, ConditionTypeClientRegistered) ||
			instance.Status.ClientId != state.Api.ClientId {
			apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
				Type:               ConditionTypeClientRegistered,
				Status:             metav1.ConditionTrue,
				ObservedGeneration: instance.GetGeneration(),
				Reason:             "Found",
				Message:            "Client found with ID " + state.Api.ClientId,
			})
		}
		// A client found by name isn't in the secret yet. Deleting the app needs its ID.
		instance.Status.ClientId = state.Api.ClientId
	}
	content := state.Secret.Content
	if content == nil || content.ClientId == "" {
		// The client ID stays: it identifies the client to delete with the app, and the one to adopt.
		apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
			Type:               ConditionTypeSecretSynced,
			Status:             metav1.ConditionFalse,
			ObservedGeneration: instance.GetGeneration(),
			Reason:             "Missing",
			Message:            "Secret has no settings for the client",
		})
		instance.Status.Authority = ""
		instance.Status.KeyIds = nil
		instance.Status.ActiveKeyExpiresAt = nil
		return
	}
	if !apimeta.IsStatusConditionTrue(instance.Status.Conditions, ConditionTypeSecretSynced) {
		apimeta.SetStatusCondition(&instance.Status.Conditions, metav1.Condition{
			Type:               ConditionTypeSecretSynced,
			Status:             metav1.ConditionTrue,
			ObservedGeneration: instance.GetGeneration(),
			Reason:             "Found",
			Message:            "Secret has the client's settings",
		})
	}
	instance.Status.ClientId = content.ClientId
	instance.Status.Authority = content.Authority
	var keyIds []string
	if content.Jwks != nil {
		keyIds = make([]string, 0, len(content.Jwks.Keys))
		for _, key := range content.Jwks.Keys {
			if key != nil { // settings someone else wrote can have a null key
				keyIds = append(keyIds, key.KeyID())
			}
		}
	}
	instance.Status.KeyIds = keyIds
	instance.Status.ActiveKeyExpiresAt = activeKeyExpiresAt(content.Jwk)
}

// activeKeyExpiresAt is when the key the app signs with expires, or nil when there is no such key.
func activeKeyExpiresAt(jwk *crypto.Jwk) *metav1.Time {
	if jwk == nil {
		return nil
	}
	expiry, ok := jwk.Expiry()
	if !ok {
		return nil
	}
	expiresAt := metav1.NewTime(expiry.UTC())
	return &expiresAt
}

func hasAuthoritativeClientIdentity(secretStateContent *SecretStateContent, statusClientId string) bool {
	return (secretStateContent != nil && strings.TrimSpace(secretStateContent.ClientId) != "") ||
		strings.TrimSpace(statusClientId) != ""
}

func shouldRequireClientIdentityForDeletion(instance *resourcesv1alpha1.MaskinportenClient) bool {
	condition := apimeta.FindStatusCondition(instance.Status.Conditions, ConditionTypeClientRegistered)
	return condition != nil && condition.Status == metav1.ConditionTrue
}

// execute applies the commands ClientState.Reconcile emits, in order, and stops at the first that fails.
// The commands after it are recorded as skipped.
func (r *Reconciler) execute(
	ctx context.Context,
	configValue *config.Config,
	currentState *ClientState,
) (CommandResultList, error) {
	ctx, span := r.tracer.Start(ctx, "maskinporten.reconcile")
	defer span.End()

	commands, err := currentState.Reconcile(r.opCtx, configValue, r.crypto, r.clock)
	if err != nil {
		return nil, fmt.Errorf("reconcile: error generating reconciliation commands: %w", err)
	}

	builders := make([]*CommandResultBuilder, len(commands))

	var firstErr error
	var createdClientId string
	for i := range commands {
		cmd := &commands[i]
		assert.That(cmd.Data != nil, "Command.Data must be non-nil")

		if data, ok := cmd.Data.(*UpdateSecretContentCommand); ok && data.SecretContent.ClientId == "" {
			// Settings for the client created earlier in this reconcile.
			content := *data.SecretContent
			content.ClientId = createdClientId
			cmd = &Command{Data: &UpdateSecretContentCommand{
				SecretContent:       &content,
				RotationFingerprint: data.RotationFingerprint,
			}}
		}

		builders[i] = NewCommandResultBuilder(cmd.Data, r.clock.Now())

		// If a previous command failed, mark remaining as skipped
		if firstErr != nil {
			setSkippedResult(builders[i], cmd.Data)
			continue
		}

		created, err := r.effects.Apply(ctx, currentState, cmd)
		if err == nil && created != nil {
			createdClientId = created.ClientId
		}
		setResult(builders[i], cmd.Data, createdClientId, err)
		if err != nil {
			firstErr = err
		}
	}

	results := make(CommandResultList, len(builders))
	for i, b := range builders {
		results[i] = b.Build()
	}

	return results, firstErr
}

// setResult records the outcome of a command that was applied. A successful command's result describes
// what it did, from the command itself.
func setResult(b *CommandResultBuilder, data any, createdClientId string, err error) {
	switch data := data.(type) {
	case *CreateClientInApiCommand:
		result := &CreateClientInApiCommandResult{Err: err}
		if err == nil {
			result.ClientId = createdClientId
			if data.Api.Req != nil {
				result.Scopes = len(data.Api.Req.Scopes)
			}
		}
		b.WithCreateClientInApiResult(result)
	case *UpdateClientInApiCommand:
		result := &UpdateClientInApiCommandResult{Err: err}
		if err == nil {
			result.ClientId = data.Api.ClientId
			if data.Api.Req != nil {
				result.Scopes = len(data.Api.Req.Scopes)
			}
			result.HasJwks = data.Api.Jwks != nil
		}
		b.WithUpdateClientInApiResult(result)
	case *UpdateSecretContentCommand:
		result := &UpdateSecretContentCommandResult{Err: err}
		if err == nil {
			result.ClientId = data.SecretContent.ClientId
			result.Authority = data.SecretContent.Authority
			result.RotationFingerprint = data.RotationFingerprint
			if data.SecretContent.Jwks != nil {
				result.KeyIds = make([]string, len(data.SecretContent.Jwks.Keys))
				for j, key := range data.SecretContent.Jwks.Keys {
					result.KeyIds[j] = key.KeyID()
				}
			}
			result.ActiveKeyExpiresAt = activeKeyExpiresAt(data.SecretContent.Jwk)
		}
		b.WithUpdateSecretContentResult(result)
	case *DeleteClientInApiCommand:
		b.WithDeleteClientInApiResult(&DeleteClientInApiCommandResult{ClientId: data.ClientId, Err: err})
	case *DeleteSecretContentCommand:
		b.WithDeleteSecretContentResult(&DeleteSecretContentCommandResult{Err: err})
	case *RemoveRotateAnnotationCommand:
		b.WithRemoveRotateAnnotationResult(&RemoveRotateAnnotationCommandResult{Err: err})
	case *AddFinalizerCommand:
		b.WithAddFinalizerResult(&AddFinalizerCommandResult{Err: err})
	case *RemoveFinalizerCommand:
		b.WithRemoveFinalizerResult(&RemoveFinalizerCommandResult{Err: err})
	default:
		assert.That(false, "unhandled command", "type", reflect.TypeOf(data).Name())
	}
}

func setSkippedResult(b *CommandResultBuilder, data any) {
	switch data.(type) {
	case *CreateClientInApiCommand:
		b.WithCreateClientInApiResult(&CreateClientInApiCommandResult{Err: ErrSkipped})
	case *UpdateClientInApiCommand:
		b.WithUpdateClientInApiResult(&UpdateClientInApiCommandResult{Err: ErrSkipped})
	case *UpdateSecretContentCommand:
		b.WithUpdateSecretContentResult(&UpdateSecretContentCommandResult{Err: ErrSkipped})
	case *DeleteClientInApiCommand:
		b.WithDeleteClientInApiResult(&DeleteClientInApiCommandResult{Err: ErrSkipped})
	case *DeleteSecretContentCommand:
		b.WithDeleteSecretContentResult(&DeleteSecretContentCommandResult{Err: ErrSkipped})
	case *RemoveRotateAnnotationCommand:
		b.WithRemoveRotateAnnotationResult(&RemoveRotateAnnotationCommandResult{Err: ErrSkipped})
	case *AddFinalizerCommand:
		b.WithAddFinalizerResult(&AddFinalizerCommandResult{Err: ErrSkipped})
	case *RemoveFinalizerCommand:
		b.WithRemoveFinalizerResult(&RemoveFinalizerCommandResult{Err: ErrSkipped})
	default:
		assert.That(false, "unhandled command", "type", reflect.TypeOf(data).Name())
	}
}
