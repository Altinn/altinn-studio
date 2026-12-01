//nolint:funlen,gocognit,gocyclo,nilnil,wrapcheck // Apply is one case per command, and returns no response for commands without a callback. Errors pass through unwrapped, so status messages show the API's and Kubernetes' own errors.
package maskinporten

import (
	"context"
	"errors"
	"fmt"
	"reflect"
	"time"

	corev1 "k8s.io/api/core/v1"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/controller/controllerutil"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	"altinn.studio/operator/internal/assert"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/maskinporten"
)

var errUnexpectedSecretType = errors.New("unexpected secret type")

// selfServiceApi is the part of HttpApiClient that effects calls.
type selfServiceApi interface {
	GetAllClients(ctx context.Context) ([]maskinporten.ClientResponse, error)
	GetClient(ctx context.Context, clientId string) (*maskinporten.ClientResponse, *crypto.Jwks, error)
	CreateClient(
		ctx context.Context,
		req *maskinporten.AddClientRequest,
		jwks *crypto.Jwks,
	) (*maskinporten.ClientResponse, error)
	UpdateClient(
		ctx context.Context,
		clientId string,
		req *maskinporten.UpdateClientRequest,
	) (*maskinporten.ClientResponse, error)
	CreateClientJwks(ctx context.Context, clientId string, jwks *crypto.Jwks) error
	DeleteClient(ctx context.Context, clientId string) error
}

// effects carries out what maskinporten.Reconciler decides, with the controller's Kubernetes client and
// the Maskinporten self-service API client.
type effects struct {
	r   *MaskinportenClientReconciler
	api selfServiceApi
}

var _ maskinporten.Effects = effects{}

func (e effects) GetAppSecret(ctx context.Context, namespace string, appId string) (*corev1.Secret, error) {
	appLabel := fmt.Sprintf("%s-%s-deployment", e.r.runtime.GetOperatorContext().ServiceOwner.Id, appId)
	var secrets corev1.SecretList
	err := e.r.List(ctx, &secrets, client.InNamespace(namespace), client.MatchingLabels{"app": appLabel})
	if err != nil {
		return nil, fmt.Errorf("failed to list secrets: %w", err)
	}
	if len(secrets.Items) > 1 {
		return nil, fmt.Errorf("%w: %d", errUnexpectedSecretCount, len(secrets.Items))
	}
	if len(secrets.Items) == 0 {
		return nil, nil // no secret yet: the Reconciler reports it
	}
	secret := &secrets.Items[0]
	if secret.Type != corev1.SecretTypeOpaque {
		return nil, fmt.Errorf("%w: %s (expected Opaque)", errUnexpectedSecretType, secret.Type)
	}
	return secret, nil
}

func (e effects) GetAllClients(ctx context.Context) ([]maskinporten.ClientResponse, error) {
	return e.api.GetAllClients(ctx)
}

func (e effects) GetClient(
	ctx context.Context,
	clientId string,
) (*maskinporten.ClientResponse, *crypto.Jwks, error) {
	return e.api.GetClient(ctx, clientId)
}

func (e effects) WriteStatus(ctx context.Context, crd *resourcesv1alpha1.MaskinportenClient) error {
	return e.r.Status().Update(ctx, crd)
}

func (e effects) Apply(ctx context.Context, state *maskinporten.ClientState, cmd *maskinporten.Command) (any, error) {
	apiClient := e.api

	switch data := cmd.Data.(type) {
	case *maskinporten.CreateClientInApiCommand:
		resp, err := apiClient.CreateClient(ctx, data.Api.Req, data.Api.Jwks)
		if err != nil {
			return nil, err
		}
		return &maskinporten.CreateClientInApiCommandResponse{Resp: resp}, nil

	case *maskinporten.UpdateClientInApiCommand:
		// Scopes first, then keys. The lifecycle tests' partial failures assume this order.
		if data.Api.Req != nil {
			updateReq := maskinporten.ConvertAddRequestToUpdateRequest(data.Api.Req)
			if _, err := apiClient.UpdateClient(ctx, data.Api.ClientId, updateReq); err != nil {
				return nil, err
			}
		}
		if data.Api.Jwks != nil {
			if err := apiClient.CreateClientJwks(ctx, data.Api.ClientId, data.Api.Jwks); err != nil {
				return nil, err
			}
		}
		return nil, nil

	case *maskinporten.UpdateSecretContentCommand:
		assert.That(
			data.SecretContent.ClientId != "",
			"UpdateSecretContentCommand should always have client ID",
		)
		assert.That(
			state.Secret.Manifest != nil,
			"Secret.Manifest must exist for UpdateSecretContentCommand",
		)
		clock := e.r.runtime.GetClock()
		return nil, e.r.updateSecretWithRetry(ctx, state.Secret.Manifest, func(s *corev1.Secret) error {
			if data.RotationFingerprint != "" {
				if s.Annotations == nil {
					s.Annotations = map[string]string{}
				}
				s.Annotations[maskinporten.AnnotationSecretVersion] = data.RotationFingerprint
				s.Annotations[maskinporten.AnnotationSecretRotatedAt] = clock.Now().UTC().Format(time.RFC3339)
			}
			return data.SecretContent.SerializeTo(s)
		}, false)

	case *maskinporten.DeleteClientInApiCommand:
		return nil, apiClient.DeleteClient(ctx, data.ClientId)

	case *maskinporten.DeleteSecretContentCommand:
		assert.That(
			state.Secret.Manifest != nil,
			"Secret.Manifest must exist for DeleteSecretContentCommand",
		)
		return nil, e.r.updateSecretWithRetry(ctx, state.Secret.Manifest, func(s *corev1.Secret) error {
			maskinporten.DeleteSecretStateContent(s)
			return nil
		}, true)

	case *maskinporten.RemoveRotateAnnotationCommand:
		rvBefore := state.Crd.ResourceVersion
		delete(state.Crd.Annotations, maskinporten.AnnotationRotateJwk)
		if err := e.r.Update(ctx, state.Crd); err != nil {
			return nil, err
		}
		assert.That(state.Crd.ResourceVersion != rvBefore, "Update must change ResourceVersion in-place")
		return nil, nil

	case *maskinporten.AddFinalizerCommand:
		rvBefore := state.Crd.ResourceVersion
		added := controllerutil.AddFinalizer(state.Crd, maskinporten.FinalizerName)
		assert.That(added, "finalizer should be added")
		if err := e.r.Update(ctx, state.Crd); err != nil {
			return nil, err
		}
		assert.That(state.Crd.ResourceVersion != rvBefore, "Update must change ResourceVersion in-place")
		return nil, nil

	case *maskinporten.RemoveFinalizerCommand:
		removed := controllerutil.RemoveFinalizer(state.Crd, maskinporten.FinalizerName)
		assert.That(removed, "finalizer should be removed")
		// No ResourceVersion assert here - object may be deleted immediately after removing last finalizer
		return nil, e.r.Update(ctx, state.Crd)

	default:
		assert.That(false, "unhandled command", "type", reflect.TypeOf(cmd.Data).Name())
		return nil, nil
	}
}
