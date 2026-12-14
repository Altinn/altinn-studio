//nolint:cyclop,errcheck,funlen,gocognit,gocritic,gocyclo,govet,maintidx,nestif,nilnil // Production-critical state logic is intentionally kept close to the pre-refactor implementation; suppress lint-driven rewrites here.
package maskinporten

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"reflect"
	"slices"
	"sort"
	"strings"
	"time"

	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/controller/controllerutil"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	"altinn.studio/operator/internal/assert"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/operatorcontext"
	"altinn.studio/operator/internal/resourcename"
)

const JsonFileName = "maskinporten-settings.json"

// AnnotationRotateJwk is used to trigger manual JWK rotation (value must be "true").
const AnnotationRotateJwk = "altinn.studio/maskinporten-rotate-jwk"

// AnnotationSecretVersion identifies the Maskinporten secret content version used by an app Deployment rollout.
const AnnotationSecretVersion = "altinn.studio/maskinporten-secret-version" // #nosec G101 -- annotation name, not a credential.

// AnnotationSecretRotatedAt records when rotated Maskinporten secret content was written.
const AnnotationSecretRotatedAt = "altinn.studio/maskinporten-secret-rotated-at" // #nosec G101 -- annotation name.

// AnnotationSecretRotationRestartedAt records when an app Deployment rollout was triggered for a rotated secret.
const AnnotationSecretRotationRestartedAt = "altinn.studio/maskinporten-secret-rotation-restarted-at" // #nosec G101 -- annotation name.

// FinalizerName is used to ensure cleanup before deletion.
const FinalizerName = "altinn.studio/maskinporten-finalizer"

// Condition types for MaskinportenClient status.
const (
	ConditionTypeReady            = "Ready"
	ConditionTypeClientRegistered = "ClientRegistered"
	ConditionTypeSecretSynced     = "SecretSynced"
	ConditionTypeRotationRestart  = "MaskinportenSecretRotationRestart"
	ConditionTypeDeleting         = "Deleting"
)

var (
	errSerializeToNilSecret        = errors.New("cant serialize to nil secret")
	errDeserializeFromNilSecret    = errors.New("cant deserialize from nil secret")
	errHydrateWithoutCRD           = errors.New("tried to hydrate client state without CRD")
	errUnexpectedAPIJWKSWithoutAPI = errors.New("unexpected condition, api resource was not created but api JWKS was")
	errEmptyClientIDFromAPI        = errors.New("received empty ClientId when building client state")
)

// MissingSecretError is returned when the app secret doesn't exist yet
// This is a recoverable error that should be handled gracefully.
type MissingSecretError struct {
	AppName string
}

func (e *MissingSecretError) Error() string {
	return "app secret not found for MaskinportenClient: " + e.AppName
}

// ClientState represents a snapshot of the state of a Maskinporten client
// across sources such as
//   - MaskinportenClient k8s CRD
//   - Maskinporten Self-Service API
//   - Altinn app k8s secret
//
// The struct is organized to reflect this and the responsibility
// of this model is to communicate a path forward in terms of reconciliation/desired state.
// You can think of this struct as a state machine without explicit states or state transitions.
// The `reconcile` function just emits a set of commands that will take the current state -> desired state.
// It does so while being pure to be easily unit-testable.
// The members of the are partially references into structs owned by other components
// in this package (such as `OidcClientRequest` which reflects the contract owned by `httpApiClient`).
// This is OK since all parts of the maskinporten package are likely to change together.
type ClientState struct {
	Secret SecretState
	Crd    *resourcesv1alpha1.MaskinportenClient
	Api    *ApiState
	AppId  string
	// DuplicateClientIds are the other clients with a name in clientNamesUsingOldest. Reconcile deletes them.
	DuplicateClientIds []string
}

type ApiState struct {
	Req      *AddClientRequest
	Jwks     *crypto.Jwks
	ClientId string
}

type SecretState struct {
	Content  *SecretStateContent
	Manifest *corev1.Secret
}

type SecretStateContent struct {
	Jwks      *crypto.Jwks `json:"Jwks"`
	Jwk       *crypto.Jwk  `json:"Jwk"`
	ClientId  string       `json:"ClientId"`
	Authority string       `json:"Authority"`
}

func (c *SecretStateContent) RotationFingerprint() string {
	if c == nil {
		return ""
	}
	keyIDs := make([]string, 0)
	if c.Jwks != nil {
		keyIDs = make([]string, 0, len(c.Jwks.Keys))
		for _, key := range c.Jwks.Keys {
			keyIDs = append(keyIDs, key.KeyID())
		}
		sort.Strings(keyIDs)
	}

	activeKeyID := ""
	if c.Jwk != nil {
		activeKeyID = c.Jwk.KeyID()
	}

	hasher := sha256.New()
	_, _ = fmt.Fprintf(hasher, "clientId=%s\nauthority=%s\nactiveKeyId=%s\n", c.ClientId, c.Authority, activeKeyID)
	for _, keyID := range keyIDs {
		_, _ = fmt.Fprintf(hasher, "keyId=%s\n", keyID)
	}
	return hex.EncodeToString(hasher.Sum(nil))
}

func (c *SecretStateContent) SerializeTo(secret *corev1.Secret) error {
	if secret == nil {
		return errSerializeToNilSecret
	}
	// Wrap in MaskinportenSettings for .NET configuration binding
	wrapper := map[string]any{
		"MaskinportenSettings": c,
	}
	data, err := json.Marshal(wrapper)
	if err != nil {
		return fmt.Errorf("serialize secret state content: %w", err)
	}
	if secret.Data == nil {
		secret.Data = make(map[string][]byte)
	}

	secret.Data[JsonFileName] = data
	return nil
}

func DeleteSecretStateContent(secret *corev1.Secret) {
	delete(secret.Data, JsonFileName)
}

func DeserializeSecretStateContent(secret *corev1.Secret) (*SecretStateContent, error) {
	if secret == nil {
		return nil, errDeserializeFromNilSecret
	}
	if secret.Data == nil {
		return nil, nil
	}
	data, ok := secret.Data[JsonFileName]
	if !ok {
		return nil, nil
	}

	// Unwrap from MaskinportenSettings wrapper
	var wrapper struct {
		MaskinportenSettings *SecretStateContent `json:"MaskinportenSettings"`
	}
	if err := json.Unmarshal(data, &wrapper); err != nil {
		return nil, fmt.Errorf("deserialize secret state content: %w", err)
	}
	return wrapper.MaskinportenSettings, nil
}

func NewClientState(
	crd *resourcesv1alpha1.MaskinportenClient,
	api *ClientResponse,
	apiJwks *crypto.Jwks,
	secret *corev1.Secret,
	secretStateContent *SecretStateContent,
) (*ClientState, error) {
	if crd == nil {
		return nil, errHydrateWithoutCRD
	}
	// During normal reconcile we require the app secret.
	// During deletion, Flux prune may remove the secret before finalizer cleanup runs.
	if secret == nil && crd.DeletionTimestamp == nil {
		return nil, &MissingSecretError{AppName: crd.Name}
	}
	if api == nil && apiJwks != nil {
		return nil, errUnexpectedAPIJWKSWithoutAPI
	}

	parsed, err := resourcename.ParseMaskinportenClientName(crd.Name)
	if err != nil {
		return nil, fmt.Errorf("parse MaskinportenClient name %q: %w", crd.Name, err)
	}
	appId := parsed.AppId

	state := &ClientState{
		AppId: appId,

		Crd: crd,
		Api: nil,
		Secret: SecretState{
			Manifest: secret,
			Content:  secretStateContent,
		},
	}

	if api != nil {
		if api.ClientId == "" {
			return nil, errEmptyClientIDFromAPI
		}
		state.Api = &ApiState{
			ClientId: api.ClientId,
			Req:      MapClientResponseToAddRequest(api),
			Jwks:     apiJwks,
		}
	}

	return state, nil
}

func getNotAfter(clock opclock.Clock, expiry time.Duration) time.Time {
	return clock.Now().UTC().Add(expiry)
}

// shouldRotateJwk determines if JWK rotation is needed.
// Returns true if:
// - force is true, OR
// - the active key's certificate has been valid for longer than the threshold, OR
// - the certificate expires within 24 hours.
func shouldRotateJwk(clock opclock.Clock, threshold time.Duration, jwks *crypto.Jwks, force bool) (bool, error) {
	if force {
		return true, nil
	}

	activeKey, err := crypto.FindActiveKey(jwks)
	if err != nil {
		return false, fmt.Errorf("find active JWK: %w", err)
	}

	cert := activeKey.Certificates()[0]
	now := clock.Now().UTC()

	// Safety net: always rotate if cert expires within 24 hours
	timeUntilExpiry := cert.NotAfter.Sub(now)
	if timeUntilExpiry <= 24*time.Hour {
		return true, nil
	}

	age := now.Sub(cert.NotBefore)
	return age >= threshold, nil
}

func (s *ClientState) getCertSubject(opCtx *operatorcontext.Context) crypto.CertSubject {
	return crypto.CertSubject{
		Organization:       opCtx.ServiceOwner.OrgName,
		OrganizationalUnit: opCtx.ServiceOwner.Id,
		CommonName:         s.AppId,
	}
}

func (s *ClientState) Reconcile(
	opCtx *operatorcontext.Context,
	configValue *config.Config,
	cryptoService *crypto.CryptoService,
	clock opclock.Clock,
) (CommandList, error) {
	// ClientState keeps the state of Maskinporten-related config
	// related to a specific app. This function evaluates current state,
	// computes desired state based on state, and returns
	// a set of commands for the controller to apply (call Maskinporten API, etc).
	// This function should be pure and easily testable.
	// For any change command that is output, status of the CRD must also be updated
	// TODO: consider producing k8s events as well? From observability pov
	//
	// Order of operations
	// 0. Ensure finalizer is present
	// 1. CRD is created
	// 2. Create initial JWKS
	// 3. Create client in Maskinporten API
	// 4. Create client JWKS in Maskinporten API
	// 5. Update secret contents with output

	// Furthermore, changes may occur during the lifecycle of the resources
	// n. Scopes change - users make changes in Studio interface
	//   n.1. Update client in Maskinporten API
	// n. Authority changes - should be rare or even unlikely
	//   n.1. Update secret contents
	// n. Cert used in JWKS expires - will happen regularly
	//   n.1. Generate next cert and JWK
	//   n.2. Update secret contents
	// n. Deletion timestamp is set on CRD (it's deleted)
	//   n.1. Delete secret contents
	//   n.2. Delete client in API

	// Other events not currently being considered
	// n. Someone deletes/modifies secret/contents by accident
	// n. Someone deletes/modifies Maskinporten API client definition by accident (it is not locked)
	// n. ???

	commands := make([]Command, 0, 4)

	if s.Crd.DeletionTimestamp != nil && !controllerutil.ContainsFinalizer(s.Crd, FinalizerName) {
		// Cleanup is done and our finalizer removed, but another finalizer keeps the CRD around.
		return commands, nil
	}

	forceRotate := s.Crd.Annotations[AnnotationRotateJwk] == "true"
	// The branches below that create new keys satisfy a forced rotation request by themselves.
	removeRotateAnnotation := func() {
		if forceRotate {
			commands = append(commands, NewRemoveRotateAnnotationCommand())
		}
	}

	// Ensure finalizer is present before any other operations
	if s.Crd.DeletionTimestamp == nil && !controllerutil.ContainsFinalizer(s.Crd, FinalizerName) {
		commands = append(commands, NewAddFinalizerCommand())
	}

	if s.Crd.DeletionTimestamp != nil {
		// The CRD is being deleted, which means we need to cleanup all associated resources
		if s.Secret.Content != nil {
			commands = append(commands, NewDeleteSecretContentCommand())
		}
		if s.Api != nil {
			commands = append(commands, NewDeleteClientInApiCommand(s.Api.ClientId))
		}
		commands = append(commands, NewRemoveFinalizerCommand())
	} else if s.Api == nil {
		// The initial case, where we have to create everything.
		removeRotateAnnotation()
		req := s.buildApiReq(opCtx)
		jwks, err := cryptoService.CreateJwks(
			s.getCertSubject(opCtx),
			getNotAfter(clock, configValue.MaskinportenController.JwkExpiry),
		)
		if err != nil {
			return nil, fmt.Errorf("create JWKS: %w", err)
		}
		publicJwks, err := jwks.ToPublic()
		if err != nil {
			return nil, fmt.Errorf("build public JWKS: %w", err)
		}
		apiState := &ApiState{
			ClientId: "", // don't know yet
			Req:      req,
			Jwks:     publicJwks,
		}
		assert.That(len(jwks.Keys) > 0, "JWKS must have at least one key", "appId", s.AppId)
		secretStateContent := &SecretStateContent{
			ClientId:  "", // the client created by the command before it
			Authority: EnsureTrailingSlash(configValue.MaskinportenApi.AuthorityUrl),
			Jwks:      jwks,
			Jwk:       jwks.Keys[0],
		}
		commands = append(commands, NewCreateClientInApiCommand(apiState))
		if s.Crd.Status.ClientId != "" {
			// The app had a client before, for example one deleted in the self-service portal and then
			// recovered as docs/maintenance.md describes. Apps on app-lib before v8.12.5, which don't
			// reload the secret, may hold its credentials and need the nightly rollout. The fingerprint
			// is computed before the client ID is known, but the new key IDs make it unique.
			commands = append(commands, NewUpdateSecretContentCommandForRotation(secretStateContent))
		} else {
			commands = append(commands, NewUpdateSecretContentCommand(secretStateContent))
		}
	} else {
		// First, so that a failed delete is retried: the next reconcile still finds the client by name.
		for _, clientId := range s.DuplicateClientIds {
			commands = append(commands, NewDeleteClientInApiCommand(clientId))
		}
		if s.Secret.Content == nil {
			// In this case, there are two possible scenarios
			// * The API client was created, but we failed to update the secret content
			// * Someone else created the API client

			// Since the private JWKS is stored in the secret, it has been lost and we need to create a new one
			jwks, err := cryptoService.CreateJwks(
				s.getCertSubject(opCtx),
				getNotAfter(clock, configValue.MaskinportenController.JwkExpiry),
			)
			if err != nil {
				return nil, fmt.Errorf("create JWKS: %w", err)
			}
			publicJwks, err := jwks.ToPublic()
			if err != nil {
				return nil, fmt.Errorf("build public JWKS: %w", err)
			}
			apiState := &ApiState{
				ClientId: s.Api.ClientId,
				Req:      nil, // signals no update
				Jwks:     publicJwks,
			}
			removeRotateAnnotation()
			commands = append(commands, NewUpdateClientInApiCommand(apiState))
			assert.That(len(jwks.Keys) > 0, "JWKS must have at least one key", "appId", s.AppId)
			secretStateContent := &SecretStateContent{
				ClientId:  s.Api.ClientId,
				Authority: EnsureTrailingSlash(configValue.MaskinportenApi.AuthorityUrl),
				Jwks:      jwks,
				Jwk:       jwks.Keys[0],
			}
			// The client's keys are replaced, so apps on app-lib before v8.12.5, which don't reload the
			// secret, need the nightly rollout.
			commands = append(commands, NewUpdateSecretContentCommandForRotation(secretStateContent))
			if !scopesEqual(s.Crd.Spec.Scopes, s.Api.Req.Scopes) {
				// Update scopes only after the credentials are restored, so that a scope the API
				// rejects doesn't also leave the app without credentials.
				commands = append(commands, NewUpdateClientInApiCommand(&ApiState{
					ClientId: s.Api.ClientId,
					Req:      s.buildApiReq(opCtx),
				}))
			}
		} else {
			authorityChanged := EnsureTrailingSlash(
				configValue.MaskinportenApi.AuthorityUrl,
			) != s.Secret.Content.Authority
			scopesChanged := !scopesEqual(s.Crd.Spec.Scopes, s.Api.Req.Scopes)

			needsRotation, err := shouldRotateJwk(
				clock,
				configValue.MaskinportenController.JwkRotationThreshold,
				s.Secret.Content.Jwks,
				forceRotate,
			)
			if err != nil {
				return nil, err
			}

			var jwks *crypto.Jwks
			if needsRotation {
				jwks, err = cryptoService.RotateJwks(
					s.getCertSubject(opCtx),
					getNotAfter(clock, configValue.MaskinportenController.JwkExpiry),
					s.Secret.Content.Jwks,
				)
				if err != nil {
					return nil, fmt.Errorf("rotate JWKS: %w", err)
				}
			}
			jwksRotated := jwks != nil

			// Consume a forced rotation request before rotating, so that one request rotates at most once.
			// If the annotation were removed after rotating and that failed, the next reconcile would rotate
			// again. Maskinporten keeps the newest two keys, so that would drop the key app pods still sign with.
			// If rotating fails after this, the request is lost and must be made again.
			if forceRotate && jwksRotated {
				commands = append(commands, NewRemoveRotateAnnotationCommand())
			}

			// Check if self service API public JWKS drifted from what we have in secret
			// (e.g., manual modification via self-service portal).
			// Expired keys don't count: the API may drop them, and rejects a key set that has one.
			// The secret keeps the previous key until the next rotation, after it has expired.
			now := clock.Now()
			apiJwksDrifted := false
			if !jwksRotated && s.Api.Jwks != nil {
				secretPublicJwks, err := s.Secret.Content.Jwks.ToPublic()
				if err != nil {
					return nil, fmt.Errorf("build public JWKS from secret: %w", err)
				}
				apiJwksDrifted = !jwksEqual(s.Api.Jwks.Unexpired(now), secretPublicJwks.Unexpired(now))
			}

			jwksChanged := jwksRotated || apiJwksDrifted

			// API updates must come before secret updates to ensure apps don't try
			// to use keys that Maskinporten doesn't know about yet

			// Handle API state changes (JWKS and/or scopes)
			if jwksChanged || scopesChanged {
				var apiPublicJwks *crypto.Jwks
				if jwksChanged {
					if jwksRotated {
						apiPublicJwks, err = jwks.ToPublic()
					} else {
						apiPublicJwks, err = s.Secret.Content.Jwks.ToPublic()
						apiPublicJwks = apiPublicJwks.Unexpired(now)
					}
					if err != nil {
						return nil, fmt.Errorf("build public JWKS for API update: %w", err)
					}
				}

				var req *AddClientRequest
				if scopesChanged {
					req = s.buildApiReq(opCtx)
				}

				apiState := &ApiState{
					ClientId: s.Api.ClientId,
					Req:      req,
					Jwks:     apiPublicJwks,
				}
				commands = append(commands, NewUpdateClientInApiCommand(apiState))
			}

			// Handle state changes that are contained in the secret (after API updates)
			if authorityChanged || jwksRotated {
				if !jwksRotated {
					jwks = s.Secret.Content.Jwks
				}
				assert.That(jwks != nil, "JWKS must be non-nil", "appId", s.AppId)
				assert.That(len(jwks.Keys) > 0, "JWKS must have at least one key", "appId", s.AppId)

				secretStateContent := &SecretStateContent{
					ClientId:  s.Api.ClientId,
					Authority: EnsureTrailingSlash(configValue.MaskinportenApi.AuthorityUrl),
					Jwks:      jwks,
					Jwk:       jwks.Keys[0],
				}
				if jwksRotated {
					commands = append(commands, NewUpdateSecretContentCommandForRotation(secretStateContent))
				} else {
					commands = append(commands, NewUpdateSecretContentCommand(secretStateContent))
				}
			}
		}
	}

	return commands, nil
}

// scopesEqual compares two scope slices as sets. The API keeps scopes in its own order, not the
// order they were sent in.
func scopesEqual(a, b []string) bool {
	return slices.Equal(scopeSet(a), scopeSet(b))
}

func scopeSet(scopes []string) []string {
	return slices.Compact(slices.Sorted(slices.Values(scopes)))
}

// EnsureTrailingSlash ensures the URL ends with a trailing slash.
// Maskinporten requires the audience claim to match the issuer exactly,
// which includes the trailing slash.
func EnsureTrailingSlash(url string) string {
	if strings.HasSuffix(url, "/") {
		return url
	}
	return url + "/"
}

// jwksEqual compares two JWKS by their key IDs.
func jwksEqual(a, b *crypto.Jwks) bool {
	if a == nil && b == nil {
		return true
	}
	if a == nil || b == nil {
		return false
	}
	if len(a.Keys) != len(b.Keys) {
		return false
	}
	aKeyIds := make(map[string]bool, len(a.Keys))
	for _, key := range a.Keys {
		aKeyIds[key.KeyID()] = true
	}
	for _, key := range b.Keys {
		if !aKeyIds[key.KeyID()] {
			return false
		}
	}
	return true
}

func getClientNameFullPrefix(context *operatorcontext.Context) string {
	return fmt.Sprintf("altinnstudiooperator-%s-%s-", context.ServiceOwner.Id, context.Environment)
}

func getClientNameServiceOwnerPrefix(context *operatorcontext.Context) string {
	return fmt.Sprintf("altinnstudiooperator-%s-", context.ServiceOwner.Id)
}

// ErrDuplicateClientName means several Maskinporten clients have the app's client name.
var ErrDuplicateClientName = errors.New("several Maskinporten clients have the app's client name")

// clientNamesUsingOldest are client names that several clients in Maskinporten have, left by bugs that
// are fixed. Only the operator can delete clients, so for these names it uses the oldest client and
// deletes the others.
var clientNamesUsingOldest = map[string]bool{
	"altinnstudiooperator-lt-tt02-decision-appeals":      true,
	"altinnstudiooperator-lt-tt02-revalidate-helicopter": true,
}

// FindClientByName returns the client with the given name, or nil if there is none. If several clients
// have the name, it returns the one with knownClientId, the client the app is known to use, such as
// the one in status, or the oldest for a name in clientNamesUsingOldest. Otherwise it returns the first
// of them with ErrDuplicateClientName: the operator can't tell which one the app should use, so outside
// deletion a person must remove the extra ones.
func FindClientByName(clients []ClientResponse, name string, knownClientId string) (*ClientResponse, error) {
	var matches []*ClientResponse
	for i := range clients {
		if clients[i].ClientName != nil && *clients[i].ClientName == name {
			matches = append(matches, &clients[i])
		}
	}
	switch len(matches) {
	case 0:
		return nil, nil
	case 1:
		return matches[0], nil
	}
	ids := make([]string, len(matches))
	for i, match := range matches {
		if knownClientId != "" && match.ClientId == knownClientId {
			return match, nil
		}
		ids[i] = match.ClientId
	}
	if clientNamesUsingOldest[name] {
		return slices.MinFunc(matches, compareCreated), nil
	}
	return matches[0], fmt.Errorf("%w: %s: %v", ErrDuplicateClientName, name, ids)
}

// compareCreated orders clients by when they were created, those without a creation time last, and
// then by client ID.
func compareCreated(a, b *ClientResponse) int {
	switch {
	case a.Created == nil && b.Created != nil:
		return 1
	case a.Created != nil && b.Created == nil:
		return -1
	case a.Created != nil && !a.Created.Equal(*b.Created):
		return a.Created.Compare(*b.Created)
	default:
		return strings.Compare(a.ClientId, b.ClientId)
	}
}

// ClientDescription is the description of the app's client in Maskinporten's self-service UI.
// docs/maintenance.md says what to do if the client is edited or deleted anyway.
func ClientDescription(context *operatorcontext.Context, appId string) string {
	return fmt.Sprintf(
		"Managed by Altinn Studio Operator for %s/%s/%s. Do not edit or delete.",
		context.ServiceOwner.Id,
		context.Environment,
		appId,
	)
}

func GetFullClientName(context *operatorcontext.Context, appId string) string {
	return getClientNameFullPrefix(context) + appId
}

func (s *ClientState) buildApiReq(context *operatorcontext.Context) *AddClientRequest {
	integrationType := IntegrationTypeMaskinporten
	appType := ApplicationTypeWeb
	tokenEndpointMethod := TokenEndpointAuthMethodPrivateKeyJwt
	clientName := GetFullClientName(context, s.AppId)
	description := ClientDescription(context, s.AppId)
	return &AddClientRequest{
		ClientName:  &clientName,
		Description: &description,
		ClientOrgno: &context.ServiceOwner.OrgNo,
		GrantTypes: []GrantType{
			GrantTypeJwtBearer,
		},
		Scopes:                  s.Crd.Spec.Scopes,
		IntegrationType:         &integrationType,
		ApplicationType:         &appType,
		TokenEndpointAuthMethod: &tokenEndpointMethod,
	}
}

type Command struct {
	Data any
}

type CommandList []Command

func (l CommandList) Strings() []string {
	result := make([]string, len(l))
	for i := range l {
		result[i] = reflect.ValueOf(l[i].Data).Elem().Type().Name()
	}

	return result
}

type CreateClientInApiCommand struct {
	Api *ApiState
}

// UpdateSecretContentCommand writes the app's Maskinporten settings to its secret. Settings without a
// client ID are for the client a CreateClientInApiCommand earlier in the same reconcile creates.
type UpdateSecretContentCommand struct {
	SecretContent       *SecretStateContent
	RotationFingerprint string
}
type UpdateClientInApiCommand struct {
	Api *ApiState
}
type DeleteClientInApiCommand struct {
	ClientId string
}
type DeleteSecretContentCommand struct {
}
type RemoveRotateAnnotationCommand struct {
}
type RemoveFinalizerCommand struct {
}
type AddFinalizerCommand struct {
}

func NewCreateClientInApiCommand(api *ApiState) Command {
	assert.That(api != nil, "CreateClientInApiCommand requires non-nil Api")
	return Command{Data: &CreateClientInApiCommand{Api: api}}
}

func NewUpdateClientInApiCommand(api *ApiState) Command {
	assert.That(api != nil, "UpdateClientInApiCommand requires non-nil Api")
	return Command{Data: &UpdateClientInApiCommand{Api: api}}
}

func NewUpdateSecretContentCommand(content *SecretStateContent) Command {
	assert.That(content != nil, "UpdateSecretContentCommand requires non-nil SecretContent")
	return Command{Data: &UpdateSecretContentCommand{SecretContent: content}}
}

func NewUpdateSecretContentCommandForRotation(content *SecretStateContent) Command {
	assert.That(content != nil, "UpdateSecretContentCommand requires non-nil SecretContent")
	fingerprint := content.RotationFingerprint()
	assert.That(fingerprint != "", "rotation secret content fingerprint must be non-empty")
	return Command{
		Data: &UpdateSecretContentCommand{
			SecretContent:       content,
			RotationFingerprint: fingerprint,
		},
	}
}

func NewDeleteClientInApiCommand(clientId string) Command {
	assert.That(clientId != "", "DeleteClientInApiCommand requires non-empty ClientId")
	return Command{Data: &DeleteClientInApiCommand{ClientId: clientId}}
}

func NewDeleteSecretContentCommand() Command {
	return Command{Data: &DeleteSecretContentCommand{}}
}

func NewRemoveRotateAnnotationCommand() Command {
	return Command{Data: &RemoveRotateAnnotationCommand{}}
}

func NewRemoveFinalizerCommand() Command {
	return Command{Data: &RemoveFinalizerCommand{}}
}

func NewAddFinalizerCommand() Command {
	return Command{Data: &AddFinalizerCommand{}}
}

// ErrSkipped indicates a command was not executed because a previous command failed.
var ErrSkipped = errors.New("skipped: previous command failed")

// CommandResult types - one per command type

type CreateClientInApiCommandResult struct {
	Err      error
	ClientId string
	Scopes   int
}

type UpdateClientInApiCommandResult struct {
	Err      error
	ClientId string
	Scopes   int
	HasJwks  bool
}

type UpdateSecretContentCommandResult struct {
	Err                 error
	ClientId            string
	Authority           string
	KeyIds              []string
	ActiveKeyExpiresAt  *metav1.Time
	RotationFingerprint string
}

type DeleteClientInApiCommandResult struct {
	Err      error
	ClientId string
}

type DeleteSecretContentCommandResult struct {
	Err error
}

type RemoveRotateAnnotationCommandResult struct {
	Err error
}

type RemoveFinalizerCommandResult struct {
	Err error
}

type AddFinalizerCommandResult struct {
	Err error
}

// CommandResult wraps a command with its execution result.
type CommandResult struct {
	Command   any // One of the *Command types
	Result    any // One of the *CommandResult types
	Timestamp time.Time
}

type CommandResultList []CommandResult

// FinalizerRemoved returns true if a RemoveFinalizerCommand was executed successfully.
// When this returns true, the CRD object has been deleted and status updates will fail.
func (l CommandResultList) FinalizerRemoved() bool {
	for _, r := range l {
		if result, ok := r.Result.(*RemoveFinalizerCommandResult); ok {
			return result.Err == nil
		}
	}
	return false
}

// CommandResultBuilder accumulates fields for building a CommandResult.
// Call Build() to get the final result with assertions.
type CommandResultBuilder struct {
	command   any
	result    any
	timestamp time.Time
}

func NewCommandResultBuilder(cmd any, timestamp time.Time) *CommandResultBuilder {
	assert.That(cmd != nil, "CommandResultBuilder requires non-nil command")
	assert.That(!timestamp.IsZero(), "CommandResultBuilder requires valid timestamp")
	return &CommandResultBuilder{
		command:   cmd,
		timestamp: timestamp,
	}
}

func (b *CommandResultBuilder) WithCreateClientInApiResult(
	result *CreateClientInApiCommandResult,
) *CommandResultBuilder {
	_, ok := b.command.(*CreateClientInApiCommand)
	assert.That(ok, "Command type mismatch: expected CreateClientInApiCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) WithUpdateClientInApiResult(
	result *UpdateClientInApiCommandResult,
) *CommandResultBuilder {
	_, ok := b.command.(*UpdateClientInApiCommand)
	assert.That(ok, "Command type mismatch: expected UpdateClientInApiCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) WithUpdateSecretContentResult(
	result *UpdateSecretContentCommandResult,
) *CommandResultBuilder {
	_, ok := b.command.(*UpdateSecretContentCommand)
	assert.That(ok, "Command type mismatch: expected UpdateSecretContentCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) WithDeleteClientInApiResult(
	result *DeleteClientInApiCommandResult,
) *CommandResultBuilder {
	_, ok := b.command.(*DeleteClientInApiCommand)
	assert.That(ok, "Command type mismatch: expected DeleteClientInApiCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) WithDeleteSecretContentResult(
	result *DeleteSecretContentCommandResult,
) *CommandResultBuilder {
	_, ok := b.command.(*DeleteSecretContentCommand)
	assert.That(ok, "Command type mismatch: expected DeleteSecretContentCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) WithRemoveRotateAnnotationResult(
	result *RemoveRotateAnnotationCommandResult,
) *CommandResultBuilder {
	_, ok := b.command.(*RemoveRotateAnnotationCommand)
	assert.That(ok, "Command type mismatch: expected RemoveRotateAnnotationCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) WithRemoveFinalizerResult(result *RemoveFinalizerCommandResult) *CommandResultBuilder {
	_, ok := b.command.(*RemoveFinalizerCommand)
	assert.That(ok, "Command type mismatch: expected RemoveFinalizerCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) WithAddFinalizerResult(result *AddFinalizerCommandResult) *CommandResultBuilder {
	_, ok := b.command.(*AddFinalizerCommand)
	assert.That(ok, "Command type mismatch: expected AddFinalizerCommand")
	b.result = result
	return b
}

func (b *CommandResultBuilder) Build() CommandResult {
	assert.That(b.result != nil, "CommandResult requires non-nil Result")
	return CommandResult{Command: b.command, Result: b.result, Timestamp: b.timestamp}
}

func MapClientResponseToAddRequest(api *ClientResponse) *AddClientRequest {
	grantTypes := make([]GrantType, len(api.GrantTypes))
	copy(grantTypes, api.GrantTypes)
	req := &AddClientRequest{
		ClientName:              api.ClientName,
		Description:             api.Description,
		ClientOrgno:             api.ClientOrgno,
		GrantTypes:              grantTypes,
		Scopes:                  api.Scopes,
		IntegrationType:         api.IntegrationType,
		ApplicationType:         api.ApplicationType,
		TokenEndpointAuthMethod: api.TokenEndpointAuthMethod,
	}
	return req
}

func ConvertAddRequestToUpdateRequest(req *AddClientRequest) *UpdateClientRequest {
	return &UpdateClientRequest{
		ClientId:                          req.ClientId,
		ClientName:                        req.ClientName,
		ClientOrgno:                       req.ClientOrgno,
		SupplierOrgno:                     req.SupplierOrgno,
		Description:                       req.Description,
		Active:                            req.Active,
		ApplicationType:                   req.ApplicationType,
		IntegrationType:                   req.IntegrationType,
		Scopes:                            req.Scopes,
		GrantTypes:                        req.GrantTypes,
		TokenEndpointAuthMethod:           req.TokenEndpointAuthMethod,
		RefreshTokenLifetime:              req.RefreshTokenLifetime,
		RefreshTokenUsage:                 req.RefreshTokenUsage,
		AccessTokenLifetime:               req.AccessTokenLifetime,
		AuthorizationLifetime:             req.AuthorizationLifetime,
		LogoUri:                           req.LogoUri,
		RedirectUris:                      req.RedirectUris,
		PostLogoutRedirectUris:            req.PostLogoutRedirectUris,
		FrontchannelLogoutSessionRequired: req.FrontchannelLogoutSessionRequired,
		FrontchannelLogoutUri:             req.FrontchannelLogoutUri,
		SsoDisabled:                       req.SsoDisabled,
		CodeChallengeMethod:               req.CodeChallengeMethod,
	}
}
