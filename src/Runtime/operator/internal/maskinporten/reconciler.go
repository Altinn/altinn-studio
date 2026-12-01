//nolint:cyclop,funlen,gocognit,gocyclo,govet,maintidx,nestif // Moved from the controller unchanged. The flow and the command switch read best in one place.
package maskinporten

import (
	"context"
	"errors"
	"fmt"
	"reflect"
	"strings"
	"time"

	"go.opentelemetry.io/otel/trace"
	corev1 "k8s.io/api/core/v1"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/controller/controllerutil"
	"sigs.k8s.io/controller-runtime/pkg/log"

	commontelemetry "altinn.studio/common/telemetry"
	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	"altinn.studio/operator/internal/assert"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/operatorcontext"
)

var (
	errUnexpectedSecretCount    = errors.New("unexpected number of secrets found")
	errUnexpectedSecretType     = errors.New("unexpected secret type")
	errDeletionIdentityRequired = errors.New("refusing deletion without client identity")
)

// SelfServiceApi is the part of the Maskinporten self-service API that the Reconciler uses. HttpApiClient
// implements it.
type SelfServiceApi interface {
	GetAllClients(ctx context.Context) ([]ClientResponse, error)
	// GetClient returns the client with its public keys, or an error wrapping ErrClientNotFound.
	GetClient(ctx context.Context, clientId string) (*ClientResponse, *crypto.Jwks, error)
	// CreateClient creates the client and then uploads its keys.
	CreateClient(ctx context.Context, req *AddClientRequest, jwks *crypto.Jwks) (*ClientResponse, error)
	UpdateClient(ctx context.Context, clientId string, req *UpdateClientRequest) (*ClientResponse, error)
	// CreateClientJwks replaces the client's keys.
	CreateClientJwks(ctx context.Context, clientId string, jwks *crypto.Jwks) error
	DeleteClient(ctx context.Context, clientId string) error
}

// Cluster is the part of Kubernetes that the Reconciler reads and writes.
type Cluster interface {
	// ListAppSecrets lists the secrets in the namespace with the app's label.
	ListAppSecrets(ctx context.Context, namespace string, appLabel string) ([]corev1.Secret, error)
	// UpdateSecret applies mutate to the secret and writes it, retrying on conflicts. With ignoreNotFound,
	// a secret that no longer exists is not an error.
	UpdateSecret(
		ctx context.Context,
		secret *corev1.Secret,
		mutate func(*corev1.Secret) error,
		ignoreNotFound bool,
	) error
	// UpdateCrd writes the MaskinportenClient's metadata and spec, and updates its ResourceVersion in place.
	UpdateCrd(ctx context.Context, crd *resourcesv1alpha1.MaskinportenClient) error
	// UpdateCrdStatus writes the MaskinportenClient's status.
	UpdateCrdStatus(ctx context.Context, crd *resourcesv1alpha1.MaskinportenClient) error
}

// Reconciler reads the state of an app's Maskinporten client from the cluster and the self-service API,
// runs the commands ClientState.Reconcile decides on, and records the outcome in the MaskinportenClient's
// status. The controller adapts it to controller-runtime, and the lifecycle tests drive it against an
// in-memory world.
type Reconciler struct {
	api     SelfServiceApi
	cluster Cluster
	opCtx   *operatorcontext.Context
	crypto  *crypto.CryptoService
	clock   opclock.Clock
	tracer  trace.Tracer
}

func NewReconciler(
	api SelfServiceApi,
	cluster Cluster,
	opCtx *operatorcontext.Context,
	cryptoService *crypto.CryptoService,
	clock opclock.Clock,
	tracer trace.Tracer,
) *Reconciler {
	return &Reconciler{
		api:     api,
		cluster: cluster,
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
	// AppLabel is the value of the app label on the app's secret.
	AppLabel string
}

func (r Request) deleting() bool {
	return !r.Instance.DeletionTimestamp.IsZero()
}

// Reconcile brings the app's client, secret and the MaskinportenClient's status in line with its spec.
// It returns a *MissingSecretError, without recording an error in status, when the app secret doesn't
// exist yet. Errors are recorded on the span in ctx.
func (r *Reconciler) Reconcile(ctx context.Context, configValue *config.Config, req Request) error {
	logger := log.FromContext(ctx)
	span := trace.SpanFromContext(ctx)
	instance := req.Instance

	currentState, err := r.FetchState(ctx, req)
	if err != nil {
		if _, ok := errors.AsType[*MissingSecretError](err); ok {
			return err
		}
		r.updateStatusWithError(ctx, err, "fetch_current_state", "fetchCurrentState failed", instance, nil)
		return err
	}

	executedCommands, err := r.execute(ctx, configValue, currentState)
	if err != nil {
		r.updateStatusWithError(ctx, err, "reconcile", "reconcile failed", instance, executedCommands)
		return err
	}

	if !req.deleting() {
		syncCredentialStatus(instance, currentState.Secret.Content)
	}

	if len(executedCommands) == 0 {
		logger.Info("No actions taken")
		reason := "NoActionsNeeded"
		message := "No actions needed"
		if req.deleting() {
			message = "No actions needed during deletion"
		}
		if err := r.updateStatus(ctx, instance, reason, message, executedCommands); err != nil {
			commontelemetry.SetError(span, "update_status", err)
			logger.Error(err, "Failed to update MaskinportenClient status")
			return err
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
		commontelemetry.SetError(span, "update_status", err)
		logger.Error(err, "Failed to update MaskinportenClient status")
		return err
	}

	logger.Info("Reconciled MaskinportenClient")
	return nil
}

// FetchState reads the app's secret and finds the app's client in the self-service API.
func (r *Reconciler) FetchState(ctx context.Context, req Request) (*ClientState, error) {
	ctx, span := r.tracer.Start(ctx, "maskinporten.fetchCurrentState")
	defer span.End()

	logger := log.FromContext(ctx)
	deleting := req.deleting()
	namespace := req.Instance.Namespace

	secrets, err := r.cluster.ListAppSecrets(ctx, namespace, req.AppLabel)
	if err != nil {
		return nil, fmt.Errorf("fetchCurrentState: failed to list secrets: %w", err)
	}
	if len(secrets) > 1 {
		return nil, fmt.Errorf("%w: %d", errUnexpectedSecretCount, len(secrets))
	}

	var secret *corev1.Secret
	if len(secrets) == 1 {
		secret = &secrets[0]
		if secret.Type != corev1.SecretTypeOpaque {
			return nil, fmt.Errorf("%w: %s (expected Opaque)", errUnexpectedSecretType, secret.Type)
		}
	}

	var mpClient *ClientResponse
	var jwks *crypto.Jwks
	var secretStateContent *SecretStateContent
	statusClientId := strings.TrimSpace(req.Instance.Status.ClientId)

	if secret != nil {
		secretStateContent, err = DeserializeSecretStateContent(secret)
		if err != nil {
			return nil, fmt.Errorf("fetchCurrentState: error getting secret state: %w", err)
		}
	}

	if secretStateContent != nil && secretStateContent.ClientId != "" {
		mpClient, jwks, err = r.api.GetClient(ctx, secretStateContent.ClientId)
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
			mpClient, jwks, err = r.api.GetClient(ctx, statusClientId)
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
			allClients, err := r.api.GetAllClients(ctx)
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
			if match != nil {
				logger.Info("Found preexisting matching client in Maskinporten API", "clientId", match.ClientId)
				mpClient, jwks, err = r.api.GetClient(ctx, match.ClientId)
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

	return clientState, nil
}

// syncCredentialStatus sets the status fields that describe the app's credentials from the secret,
// so they stay right when an earlier reconcile changed the secret but failed to write status.
// Command results applied by updateStatus take precedence.
func syncCredentialStatus(instance *resourcesv1alpha1.MaskinportenClient, content *SecretStateContent) {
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

func hasAuthoritativeClientIdentity(secretStateContent *SecretStateContent, statusClientId string) bool {
	return (secretStateContent != nil && strings.TrimSpace(secretStateContent.ClientId) != "") ||
		strings.TrimSpace(statusClientId) != ""
}

func shouldRequireClientIdentityForDeletion(instance *resourcesv1alpha1.MaskinportenClient) bool {
	condition := apimeta.FindStatusCondition(instance.Status.Conditions, ConditionTypeClientRegistered)
	return condition != nil && condition.Status == metav1.ConditionTrue
}

// execute runs the commands ClientState.Reconcile emits, in order, and stops at the first that fails.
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
	for i := range commands {
		cmd := &commands[i]
		assert.That(cmd.Data != nil, "Command.Data must be non-nil")

		builders[i] = NewCommandResultBuilder(cmd.Data, r.clock.Now())

		// If a previous command failed, mark remaining as skipped
		if firstErr != nil {
			setSkippedResult(builders[i], cmd.Data)
			continue
		}

		switch data := cmd.Data.(type) {
		case *CreateClientInApiCommand:
			scopes := 0
			if data.Api.Req != nil {
				scopes = len(data.Api.Req.Scopes)
			}
			resp, err := r.api.CreateClient(ctx, data.Api.Req, data.Api.Jwks)
			if err != nil {
				builders[i].WithCreateClientInApiResult(&CreateClientInApiCommandResult{Err: err})
				firstErr = err
				continue
			}
			if err = cmd.Callback(&CreateClientInApiCommandResponse{Resp: resp}); err != nil {
				builders[i].WithCreateClientInApiResult(&CreateClientInApiCommandResult{Err: err})
				firstErr = err
				continue
			}
			builders[i].WithCreateClientInApiResult(&CreateClientInApiCommandResult{
				ClientId: data.Api.ClientId,
				Scopes:   scopes,
			})

		case *UpdateClientInApiCommand:
			scopes := 0
			if data.Api.Req != nil {
				scopes = len(data.Api.Req.Scopes)
				updateReq := ConvertAddRequestToUpdateRequest(data.Api.Req)
				if _, err := r.api.UpdateClient(ctx, data.Api.ClientId, updateReq); err != nil {
					builders[i].WithUpdateClientInApiResult(&UpdateClientInApiCommandResult{Err: err})
					firstErr = err
					continue
				}
			}
			if data.Api.Jwks != nil {
				if err := r.api.CreateClientJwks(ctx, data.Api.ClientId, data.Api.Jwks); err != nil {
					builders[i].WithUpdateClientInApiResult(&UpdateClientInApiCommandResult{Err: err})
					firstErr = err
					continue
				}
			}
			builders[i].WithUpdateClientInApiResult(&UpdateClientInApiCommandResult{
				ClientId: data.Api.ClientId,
				Scopes:   scopes,
				HasJwks:  data.Api.Jwks != nil,
			})

		case *UpdateSecretContentCommand:
			assert.That(
				data.SecretContent.ClientId != "",
				"UpdateSecretContentCommand should always have client ID",
			)
			assert.That(
				currentState.Secret.Manifest != nil,
				"Secret.Manifest must exist for UpdateSecretContentCommand",
			)
			err := r.cluster.UpdateSecret(ctx, currentState.Secret.Manifest, func(s *corev1.Secret) error {
				if data.RotationFingerprint != "" {
					if s.Annotations == nil {
						s.Annotations = map[string]string{}
					}
					s.Annotations[AnnotationSecretVersion] = data.RotationFingerprint
					s.Annotations[AnnotationSecretRotatedAt] = r.clock.Now().UTC().Format(time.RFC3339)
				}
				return data.SecretContent.SerializeTo(s)
			}, false)
			if err != nil {
				builders[i].WithUpdateSecretContentResult(&UpdateSecretContentCommandResult{Err: err})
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
			builders[i].WithUpdateSecretContentResult(&UpdateSecretContentCommandResult{
				ClientId:            data.SecretContent.ClientId,
				Authority:           data.SecretContent.Authority,
				KeyIds:              keyIds,
				RotationFingerprint: data.RotationFingerprint,
			})

		case *DeleteClientInApiCommand:
			if err := r.api.DeleteClient(ctx, data.ClientId); err != nil {
				builders[i].WithDeleteClientInApiResult(&DeleteClientInApiCommandResult{
					ClientId: data.ClientId,
					Err:      err,
				})
				firstErr = err
				continue
			}
			builders[i].WithDeleteClientInApiResult(&DeleteClientInApiCommandResult{
				ClientId: data.ClientId,
			})

		case *DeleteSecretContentCommand:
			assert.That(
				currentState.Secret.Manifest != nil,
				"Secret.Manifest must exist for DeleteSecretContentCommand",
			)
			err := r.cluster.UpdateSecret(ctx, currentState.Secret.Manifest, func(s *corev1.Secret) error {
				DeleteSecretStateContent(s)
				return nil
			}, true)
			if err != nil {
				builders[i].WithDeleteSecretContentResult(&DeleteSecretContentCommandResult{Err: err})
				firstErr = err
				continue
			}
			builders[i].WithDeleteSecretContentResult(&DeleteSecretContentCommandResult{})

		case *RemoveRotateAnnotationCommand:
			rvBefore := currentState.Crd.ResourceVersion
			delete(currentState.Crd.Annotations, AnnotationRotateJwk)
			if err := r.cluster.UpdateCrd(ctx, currentState.Crd); err != nil {
				builders[i].WithRemoveRotateAnnotationResult(&RemoveRotateAnnotationCommandResult{Err: err})
				firstErr = err
				continue
			}
			assert.That(currentState.Crd.ResourceVersion != rvBefore, "Update must change ResourceVersion in-place")
			builders[i].WithRemoveRotateAnnotationResult(&RemoveRotateAnnotationCommandResult{})

		case *AddFinalizerCommand:
			rvBefore := currentState.Crd.ResourceVersion
			added := controllerutil.AddFinalizer(currentState.Crd, FinalizerName)
			assert.That(added, "finalizer should be added")
			if err := r.cluster.UpdateCrd(ctx, currentState.Crd); err != nil {
				builders[i].WithAddFinalizerResult(&AddFinalizerCommandResult{Err: err})
				firstErr = err
				continue
			}
			assert.That(currentState.Crd.ResourceVersion != rvBefore, "Update must change ResourceVersion in-place")
			builders[i].WithAddFinalizerResult(&AddFinalizerCommandResult{})

		case *RemoveFinalizerCommand:
			removed := controllerutil.RemoveFinalizer(currentState.Crd, FinalizerName)
			assert.That(removed, "finalizer should be removed")
			if err := r.cluster.UpdateCrd(ctx, currentState.Crd); err != nil {
				builders[i].WithRemoveFinalizerResult(&RemoveFinalizerCommandResult{Err: err})
				firstErr = err
				continue
			}
			// No ResourceVersion assert here - object may be deleted immediately after removing last finalizer
			builders[i].WithRemoveFinalizerResult(&RemoveFinalizerCommandResult{})

		default:
			assert.That(false, "unhandled command", "type", reflect.TypeOf(cmd.Data).Name())
		}
	}

	results := make(CommandResultList, len(builders))
	for i, b := range builders {
		results[i] = b.Build()
	}

	return results, firstErr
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
