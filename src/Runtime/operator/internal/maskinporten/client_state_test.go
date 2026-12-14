package maskinporten

import (
	"context"
	"encoding/json"
	"fmt"
	"reflect"
	"strings"
	"testing"
	"time"

	. "github.com/onsi/gomega"
	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/controller/controllerutil"

	"altinn.studio/common/snapshot"
	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/operatorcontext"
	"altinn.studio/operator/internal/testutils"
)

// Test constants.
const (
	testClientId                    = "test-client-id-123"
	testAuthority                   = "https://test.maskinporten.no"
	testSecretStateContentAuthority = testAuthority + "/" // Maskinporten requires trailing slash in audience claim
	testAppId                       = "testapp"
)

var (
	testScopes   = []string{"altinn:test/scope.read"}
	testCertSubj = crypto.CertSubject{
		Organization:       "Testdepartementet",
		OrganizationalUnit: "ttd",
		CommonName:         testAppId,
	}
)

// --- Test Dependencies ---

type fixture struct {
	crypto  *crypto.CryptoService
	clock   *opclock.FakeClock
	config  *config.Config
	context *operatorcontext.Context
}

func newFixture() *fixture {
	ctx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	clock := opclock.NewFakeClockAt(time.Date(2024, 1, 1, 0, 0, 0, 0, time.UTC))
	random := testutils.NewDeterministicRand()
	cryptoService := crypto.NewDefaultService(clock, random)

	cfg := &config.Config{
		MaskinportenApi: config.MaskinportenApiConfig{
			AuthorityUrl: testAuthority,
		},
		MaskinportenController: config.MaskinportenControllerConfig{
			JwkRotationThreshold: 23 * 24 * time.Hour, // 23 days
			JwkExpiry:            30 * 24 * time.Hour, // 30 days
		},
	}

	return &fixture{
		crypto:  cryptoService,
		clock:   clock,
		config:  cfg,
		context: ctx,
	}
}

func (d *fixture) getNotAfter() time.Time {
	return d.clock.Now().UTC().Add(time.Hour * 24 * 30)
}

func newClientStateForSnapshot(
	g *WithT,
	crd *resourcesv1alpha1.MaskinportenClient,
	jwks *crypto.Jwks,
	secretContent *SecretStateContent,
) *ClientState {
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		createSecret("ttd-"+testAppId),
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	return state
}

func assertReconcileSnapshot(
	t *testing.T,
	crd *resourcesv1alpha1.MaskinportenClient,
	beforeState func(g *WithT, deps *fixture) *SecretStateContent,
	advance func(deps *fixture),
) {
	t.Helper()

	g := NewWithT(t)
	deps := newFixture()
	secretContent := beforeState(g, deps)
	state := newClientStateForSnapshot(g, crd, secretContent.Jwks, secretContent)
	advance(deps)

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

// --- CRD Builder ---

type CrdOption func(*resourcesv1alpha1.MaskinportenClient)

func WithDeletionTimestamp(t time.Time) CrdOption {
	return func(c *resourcesv1alpha1.MaskinportenClient) {
		mt := metav1.NewTime(t)
		c.DeletionTimestamp = &mt
	}
}

func WithFinalizer() CrdOption {
	return func(c *resourcesv1alpha1.MaskinportenClient) {
		controllerutil.AddFinalizer(c, FinalizerName)
	}
}

func WithAnnotation(key, value string) CrdOption {
	return func(c *resourcesv1alpha1.MaskinportenClient) {
		if c.Annotations == nil {
			c.Annotations = make(map[string]string)
		}
		c.Annotations[key] = value
	}
}

func WithScopes(scopes []string) CrdOption {
	return func(c *resourcesv1alpha1.MaskinportenClient) {
		c.Spec.Scopes = scopes
	}
}

func createCrd(opts ...CrdOption) *resourcesv1alpha1.MaskinportenClient {
	crd := &resourcesv1alpha1.MaskinportenClient{
		ObjectMeta: metav1.ObjectMeta{
			Name:      "ttd-" + testAppId,
			Namespace: "default",
		},
		Spec: resourcesv1alpha1.MaskinportenClientSpec{
			Scopes: testScopes,
		},
	}

	for _, opt := range opts {
		opt(crd)
	}

	return crd
}

// --- Secret Builder ---

func createSecret(name string) *corev1.Secret {
	f := false
	return &corev1.Secret{
		Immutable: &f,
		ObjectMeta: metav1.ObjectMeta{
			Name:      name + "-deployment-secrets",
			Namespace: "default",
		},
		Type: corev1.SecretTypeOpaque,
		Data: make(map[string][]byte),
	}
}

// --- Snapshot Types ---

type CommandSnapshot struct {
	Type      string   `json:"type"`
	ClientId  string   `json:"clientId,omitempty"`
	Scopes    []string `json:"scopes,omitempty"`
	Authority string   `json:"authority,omitempty"`
	KeyIds    []string `json:"keyIds,omitempty"`
	Expiries  []string `json:"expiries,omitempty"` // ISO 8601 timestamps of certificate NotAfter
}

type CommandListSnapshot []CommandSnapshot

func extractKeyIds(jwks *crypto.Jwks) []string {
	if jwks == nil {
		return nil
	}
	ids := make([]string, len(jwks.Keys))
	for i, k := range jwks.Keys {
		ids[i] = k.KeyID()
	}
	return ids
}

func extractExpiries(jwks *crypto.Jwks) []string {
	if jwks == nil {
		return nil
	}
	expiries := make([]string, 0, len(jwks.Keys))
	for _, k := range jwks.Keys {
		certs := k.Certificates()
		if len(certs) > 0 {
			// Use the first certificate's NotAfter, format as ISO 8601
			expiries = append(expiries, certs[0].NotAfter.UTC().Format(time.RFC3339))
		}
	}
	return expiries
}

func toSnapshot(commands CommandList) CommandListSnapshot {
	result := make(CommandListSnapshot, len(commands))
	for i, cmd := range commands {
		snap := CommandSnapshot{Type: commandTypeName(cmd.Data)}

		switch c := cmd.Data.(type) {
		case *CreateClientInApiCommand:
			snap.Scopes = c.Api.Req.Scopes
			snap.KeyIds = extractKeyIds(c.Api.Jwks)
			snap.Expiries = extractExpiries(c.Api.Jwks)
		case *UpdateClientInApiCommand:
			snap.ClientId = c.Api.ClientId
			if c.Api.Req != nil {
				snap.Scopes = c.Api.Req.Scopes
			}
			if c.Api.Jwks != nil {
				snap.KeyIds = extractKeyIds(c.Api.Jwks)
				snap.Expiries = extractExpiries(c.Api.Jwks)
			}
		case *UpdateSecretContentCommand:
			snap.ClientId = c.SecretContent.ClientId
			snap.Authority = c.SecretContent.Authority
			snap.KeyIds = extractKeyIds(c.SecretContent.Jwks)
			snap.Expiries = extractExpiries(c.SecretContent.Jwks)
		case *DeleteClientInApiCommand:
			snap.ClientId = c.ClientId
		}
		result[i] = snap
	}
	return result
}

func commandTypeName(cmd any) string {
	return strings.TrimSuffix(reflect.TypeOf(cmd).Elem().Name(), "Command")
}

func toCompactSnapshotJSON(commands CommandList) []byte {
	entries := toSnapshot(commands)
	if len(entries) == 0 {
		return []byte("[]\n")
	}
	lines := make([]string, len(entries))
	for i, cmd := range entries {
		b, err := json.Marshal(cmd)
		if err != nil {
			panic(fmt.Sprintf("marshal command snapshot: %v", err))
		}
		lines[i] = " " + string(b)
	}
	return []byte("[\n" + strings.Join(lines, ",\n") + "\n]\n")
}

// =============================================================================
// Lifecycle Scenario Tests
// =============================================================================

func TestReconcile_FreshCreate(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)

	state, err := NewClientState(crd, nil, nil, secret, nil)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_ApiExistsSecretLost(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		nil,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
	// The client's keys are replaced, so apps holding the old key need the nightly rollout.
	g.Expect(findUpdateSecretContentCommand(commands).RotationFingerprint).NotTo(BeEmpty())
}

func TestReconcile_ApiExistsSecretLostWithScopeChange(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer(), WithScopes([]string{"altinn:test/scope.read", "altinn:test/scope.write"}))
	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		createSecret("ttd-"+testAppId),
		nil,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	// Credentials are restored before the scope update, which the API may reject. The controller
	// stops at the first failing command, so the order is what keeps the credentials working.
	g.Expect(commands.Strings()).To(Equal([]string{
		"UpdateClientInApiCommand", "UpdateSecretContentCommand", "UpdateClientInApiCommand",
	}))
	keys, ok := commands[0].Data.(*UpdateClientInApiCommand)
	g.Expect(ok).To(BeTrue())
	g.Expect(keys.Api.Jwks).NotTo(BeNil())
	g.Expect(keys.Api.Req).To(BeNil())
	scopes, ok := commands[2].Data.(*UpdateClientInApiCommand)
	g.Expect(ok).To(BeTrue())
	g.Expect(scopes.Api.Jwks).To(BeNil())
	g.Expect(scopes.Api.Req.Scopes).To(Equal(crd.Spec.Scopes))
}

func TestReconcile_NewClientAfterEarlierOne(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	// Status names an earlier client, for example one deleted in the self-service portal, whose
	// settings were removed from the secret as docs/maintenance.md describes.
	crd := createCrd(WithFinalizer())
	crd.Status.ClientId = "deleted-client-id"
	state, err := NewClientState(crd, nil, nil, createSecret("ttd-"+testAppId), nil)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	g.Expect(commands.Strings()).To(Equal([]string{"CreateClientInApiCommand", "UpdateSecretContentCommand"}))
	g.Expect(findUpdateSecretContentCommand(commands).RotationFingerprint).
		NotTo(BeEmpty(), "apps that don't reload the secret must get the new client through a rollout")
}

func TestReconcile_DeletionHeldByAnotherFinalizer(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	// Cleanup is done and our finalizer removed, but another finalizer keeps the CRD.
	crd := createCrd(WithDeletionTimestamp(deps.clock.Now()))
	crd.Finalizers = []string{"example.com/other"}
	state, err := NewClientState(crd, nil, nil, nil, nil)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(commands).To(BeEmpty())
}

func TestFindClientByName(t *testing.T) {
	name := "altinnstudiooperator-ttd-localtest-app"
	other := "altinnstudiooperator-ttd-localtest-other"
	client := func(id string, name *string) ClientResponse { return ClientResponse{ClientId: id, ClientName: name} }

	t.Run("none", func(t *testing.T) {
		g := NewWithT(t)
		match, err := FindClientByName([]ClientResponse{client("a", &other), client("b", nil)}, name, "")
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(match).To(BeNil())
	})
	t.Run("one", func(t *testing.T) {
		g := NewWithT(t)
		match, err := FindClientByName([]ClientResponse{client("a", &other), client("b", &name)}, name, "")
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(match.ClientId).To(Equal("b"))
	})
	t.Run("several", func(t *testing.T) {
		g := NewWithT(t)
		match, err := FindClientByName([]ClientResponse{client("a", &name), client("b", &name)}, name, "c")
		g.Expect(err).To(MatchError(ErrDuplicateClientName))
		g.Expect(match.ClientId).To(Equal("a"), "the first match, for deletion to fall back to")
	})
	t.Run("several, one of them known", func(t *testing.T) {
		g := NewWithT(t)
		match, err := FindClientByName([]ClientResponse{client("a", &name), client("b", &name)}, name, "b")
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(match.ClientId).To(Equal("b"))
	})
	t.Run("several, for a name that uses the oldest", func(t *testing.T) {
		g := NewWithT(t)
		opCtx := &operatorcontext.Context{ServiceOwner: operatorcontext.ServiceOwner{Id: "lt"}, Environment: "tt02"}
		g.Expect(clientNamesUsingOldest).To(HaveKey(GetFullClientName(opCtx, "revalidate-helicopter")))
		name := GetFullClientName(opCtx, "decision-appeals")
		created := func(id string, day int) ClientResponse {
			at := time.Date(2026, 1, day, 0, 0, 0, 0, time.UTC)
			return ClientResponse{ClientId: id, ClientName: &name, Created: &at}
		}
		clients := []ClientResponse{created("a", 2), client("b", &name), created("d", 1), created("c", 1)}
		match, err := FindClientByName(clients, name, "")
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(match.ClientId).To(Equal("c"))
	})
}

func TestReconcile_ScopesChanged(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	newScopes := []string{"altinn:new/scope.write"}
	crd := createCrd(WithFinalizer(), WithScopes(newScopes))
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_AuthorityChanged(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: "https://old.authority.no",
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_ScopesAndAuthorityChanged(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	newScopes := []string{"altinn:new/scope.write"}
	crd := createCrd(WithFinalizer(), WithScopes(newScopes))
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: "https://old.authority.no",
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_ScopesAndJwksRotation(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	newScopes := []string{"altinn:new/scope.write"}
	crd := createCrd(WithFinalizer(), WithScopes(newScopes))
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	deps.clock.Advance(time.Hour * 24 * 24)

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_AuthorityAndJwksRotation(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: "https://old.authority.no",
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	deps.clock.Advance(time.Hour * 24 * 24)

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_Deletion(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(
		WithFinalizer(),
		WithDeletionTimestamp(deps.clock.Now()),
	)
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(crd, &ClientResponse{ClientId: testClientId}, publicJwks, secret, secretContent)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_DeletionApiAlreadyGone(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(
		WithFinalizer(),
		WithDeletionTimestamp(deps.clock.Now()),
	)
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(crd, nil, nil, secret, secretContent)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_DeletionNoSecretContent(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(
		WithFinalizer(),
		WithDeletionTimestamp(deps.clock.Now()),
	)
	secret := createSecret("ttd-" + testAppId)

	state, err := NewClientState(crd, &ClientResponse{ClientId: testClientId}, publicJwks, secret, nil)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_DeletionNoApiNoSecretContent(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	crd := createCrd(
		WithFinalizer(),
		WithDeletionTimestamp(deps.clock.Now()),
	)
	secret := createSecret("ttd-" + testAppId)

	state, err := NewClientState(crd, nil, nil, secret, nil)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestForcedRotation_IgnoredDuringDeletion(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(
		WithFinalizer(),
		WithDeletionTimestamp(deps.clock.Now()),
		WithAnnotation(AnnotationRotateJwk, "true"),
	)
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(crd, &ClientResponse{ClientId: testClientId}, publicJwks, secret, secretContent)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_NoChanges(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_ApiJwksMismatchSecret(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	secretJwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())

	deps.clock.Advance(time.Second)
	apiJwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	apiPublicJwks, err := apiJwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      secretJwks,
		Jwk:       secretJwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		apiPublicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_ExpiredPreviousKey(t *testing.T) {
	newState := func(g *WithT, deps *fixture, apiKeys func(secret *crypto.Jwks) *crypto.Jwks) (*ClientState, *crypto.Jwks) {
		jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
		g.Expect(err).NotTo(HaveOccurred())
		deps.clock.Advance(time.Hour * 24 * 25)
		rotated, err := deps.crypto.RotateJwks(testCertSubj, deps.getNotAfter(), jwks)
		g.Expect(err).NotTo(HaveOccurred())
		deps.clock.Advance(time.Hour * 24 * 6) // the previous key has expired; the active one is 6 days old
		public, err := rotated.ToPublic()
		g.Expect(err).NotTo(HaveOccurred())

		state, err := NewClientState(
			createCrd(WithFinalizer()),
			&ClientResponse{ClientId: testClientId, Scopes: testScopes},
			apiKeys(public),
			createSecret("ttd-"+testAppId),
			&SecretStateContent{
				ClientId:  testClientId,
				Authority: testSecretStateContentAuthority,
				Jwks:      rotated,
				Jwk:       rotated.Keys[0],
			},
		)
		g.Expect(err).NotTo(HaveOccurred())
		return state, public
	}

	t.Run("kept by the API", func(t *testing.T) {
		g := NewWithT(t)
		deps := newFixture()
		state, _ := newState(g, deps, func(secret *crypto.Jwks) *crypto.Jwks {
			// As HttpApiClient decodes them.
			data, err := json.Marshal(secret)
			g.Expect(err).NotTo(HaveOccurred())
			var decoded crypto.Jwks
			g.Expect(json.Unmarshal(data, &decoded)).To(Succeed())
			return &decoded
		})

		commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(commands.Strings()).To(BeEmpty())
	})

	t.Run("dropped by the API", func(t *testing.T) {
		g := NewWithT(t)
		deps := newFixture()
		state, _ := newState(g, deps, func(secret *crypto.Jwks) *crypto.Jwks {
			return crypto.NewJwks(secret.Keys[0])
		})

		commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(commands.Strings()).To(BeEmpty())
	})

	t.Run("left out when the keys are uploaded again", func(t *testing.T) {
		g := NewWithT(t)
		deps := newFixture()
		state, public := newState(g, deps, func(*crypto.Jwks) *crypto.Jwks {
			return crypto.NewJwks() // emptied in the portal
		})

		commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(commands).To(HaveLen(1))
		update, ok := commands[0].Data.(*UpdateClientInApiCommand)
		g.Expect(ok).To(BeTrue())
		g.Expect(update.Api.Jwks.Keys).To(HaveLen(1))
		g.Expect(update.Api.Jwks.Keys[0].KeyID()).To(Equal(public.Keys[0].KeyID()))
	})
}

func TestReconcile_ApiJwksEmpty(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	secretJwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())

	// API returns empty JWKS (e.g., keys deleted via self-service portal)
	emptyApiJwks := &crypto.Jwks{Keys: []*crypto.Jwk{}}

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      secretJwks,
		Jwk:       secretJwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		emptyApiJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	// Should detect drift and re-upload secret's JWKS to API
	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

// =============================================================================
// JWK Rotation Tests
// =============================================================================

func TestJwkRotation_NotNeededYet(t *testing.T) {
	assertReconcileSnapshot(
		t,
		createCrd(WithFinalizer()),
		func(g *WithT, deps *fixture) *SecretStateContent {
			jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
			g.Expect(err).NotTo(HaveOccurred())
			return &SecretStateContent{
				ClientId:  testClientId,
				Authority: testSecretStateContentAuthority,
				Jwks:      jwks,
				Jwk:       jwks.Keys[0],
			}
		},
		func(deps *fixture) { deps.clock.Advance(time.Hour * 24 * 10) },
	)
}

func TestJwkRotation_TriggeredAtThreshold(t *testing.T) {
	assertReconcileSnapshot(
		t,
		createCrd(WithFinalizer()),
		func(g *WithT, deps *fixture) *SecretStateContent {
			jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
			g.Expect(err).NotTo(HaveOccurred())
			return &SecretStateContent{
				ClientId:  testClientId,
				Authority: testSecretStateContentAuthority,
				Jwks:      jwks,
				Jwk:       jwks.Keys[0],
			}
		},
		func(deps *fixture) { deps.clock.Advance(time.Hour * 24 * 24) },
	)
}

func TestJwkRotation_AddsSecretRotationFingerprint(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()
	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	state, err := NewClientState(
		createCrd(WithFinalizer()),
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		createSecret("ttd-"+testAppId),
		&SecretStateContent{
			ClientId:  testClientId,
			Authority: testSecretStateContentAuthority,
			Jwks:      jwks,
			Jwk:       jwks.Keys[0],
		},
	)
	g.Expect(err).NotTo(HaveOccurred())

	deps.clock.Advance(time.Hour * 24 * 24)
	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	command := findUpdateSecretContentCommand(commands)
	g.Expect(command).NotTo(BeNil())
	g.Expect(command.RotationFingerprint).NotTo(BeEmpty())
	g.Expect(command.RotationFingerprint).To(Equal(command.SecretContent.RotationFingerprint()))
}

func TestAuthorityOnlySecretUpdateDoesNotAddRotationFingerprint(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()
	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	state, err := NewClientState(
		createCrd(WithFinalizer()),
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		createSecret("ttd-"+testAppId),
		&SecretStateContent{
			ClientId:  testClientId,
			Authority: "https://old.authority.no/",
			Jwks:      jwks,
			Jwk:       jwks.Keys[0],
		},
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	command := findUpdateSecretContentCommand(commands)
	g.Expect(command).NotTo(BeNil())
	g.Expect(command.RotationFingerprint).To(BeEmpty())
}

func TestJwkRotation_SecondRotation(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())

	deps.clock.Advance(time.Hour * 24 * 24)
	rotatedJwks, err := deps.crypto.RotateJwks(testCertSubj, deps.getNotAfter(), jwks)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(rotatedJwks).NotTo(BeNil())

	publicJwks, err := rotatedJwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer())
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      rotatedJwks,
		Jwk:       rotatedJwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	deps.clock.Advance(time.Hour * 24 * 25)

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

// =============================================================================
// Forced Rotation Tests
// =============================================================================

func TestForcedRotation_ViaAnnotation(t *testing.T) {
	assertReconcileSnapshot(
		t,
		createCrd(WithFinalizer(), WithAnnotation(AnnotationRotateJwk, "true")),
		func(g *WithT, deps *fixture) *SecretStateContent {
			jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
			g.Expect(err).NotTo(HaveOccurred())
			return &SecretStateContent{
				ClientId:  testClientId,
				Authority: testSecretStateContentAuthority,
				Jwks:      jwks,
				Jwk:       jwks.Keys[0],
			}
		},
		func(*fixture) {},
	)
}

func findUpdateSecretContentCommand(commands CommandList) *UpdateSecretContentCommand {
	for _, command := range commands {
		if updateSecretCommand, ok := command.Data.(*UpdateSecretContentCommand); ok {
			return updateSecretCommand
		}
	}
	return nil
}

func TestForcedRotation_AnnotationValueNotTrue(t *testing.T) {
	assertReconcileSnapshot(
		t,
		createCrd(WithFinalizer(), WithAnnotation(AnnotationRotateJwk, "false")),
		func(g *WithT, deps *fixture) *SecretStateContent {
			jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
			g.Expect(err).NotTo(HaveOccurred())
			return &SecretStateContent{
				ClientId:  testClientId,
				Authority: testSecretStateContentAuthority,
				Jwks:      jwks,
				Jwk:       jwks.Keys[0],
			}
		},
		func(*fixture) {},
	)
}

// =============================================================================
// Edge Case / Error Tests
// =============================================================================

func TestNewClientState_MissingSecret(t *testing.T) {
	g := NewWithT(t)

	crd := createCrd()

	_, err := NewClientState(crd, nil, nil, nil, nil)
	g.Expect(err).To(HaveOccurred())

	var missingErr *MissingSecretError
	g.Expect(err).To(BeAssignableToTypeOf(missingErr))
}

func TestNewClientState_MissingSecretDuringDeletion(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	crd := createCrd(
		WithFinalizer(),
		WithDeletionTimestamp(deps.clock.Now()),
	)

	state, err := NewClientState(crd, &ClientResponse{ClientId: testClientId}, nil, nil, nil)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(commands).To(HaveLen(2))
	g.Expect(commands[0].Data).To(BeAssignableToTypeOf(&DeleteClientInApiCommand{}))
	g.Expect(commands[1].Data).To(BeAssignableToTypeOf(&RemoveFinalizerCommand{}))
}

func TestNewClientState_NilCrd(t *testing.T) {
	g := NewWithT(t)

	secret := createSecret("ttd-" + testAppId)

	_, err := NewClientState(nil, nil, nil, secret, nil)
	g.Expect(err).To(HaveOccurred())
	g.Expect(err.Error()).To(ContainSubstring("CRD"))
}

func TestNewClientState_MalformedCrdName(t *testing.T) {
	g := NewWithT(t)

	// Name without hyphen separator
	crd := &resourcesv1alpha1.MaskinportenClient{
		ObjectMeta: metav1.ObjectMeta{
			Name:      "badname",
			Namespace: "default",
		},
	}
	secret := createSecret("badname")

	_, err := NewClientState(crd, nil, nil, secret, nil)
	g.Expect(err).To(HaveOccurred())
	g.Expect(err.Error()).To(ContainSubstring("invalid MaskinportenClient resource name"))
}

func TestNewClientState_EmptyClientIdFromApi(t *testing.T) {
	g := NewWithT(t)

	crd := createCrd()
	secret := createSecret("ttd-" + testAppId)

	// API response with empty ClientId
	_, err := NewClientState(crd, &ClientResponse{ClientId: ""}, nil, secret, nil)
	g.Expect(err).To(HaveOccurred())
	g.Expect(err.Error()).To(ContainSubstring("empty ClientId"))
}

func TestNewClientState_ApiJwksWithoutApi(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd()
	secret := createSecret("ttd-" + testAppId)

	// JWKS without API response is invalid
	_, err = NewClientState(crd, nil, jwks, secret, nil)
	g.Expect(err).To(HaveOccurred())
	g.Expect(err.Error()).To(ContainSubstring("api resource was not created but api JWKS was"))
}

func TestReconcile_EmptyScopes(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer(), WithScopes([]string{}))
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: []string{}},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_NilVsEmptyScopes(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer())
	crd.Spec.Scopes = nil
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: []string{}},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_ScopesInAnotherOrder(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	crd := createCrd(WithFinalizer(), WithScopes([]string{"altinn:test/scope.write", "altinn:test/scope.read"}))
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: testSecretStateContentAuthority,
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: []string{"altinn:test/scope.read", "altinn:test/scope.write"}},
		publicJwks,
		createSecret("ttd-"+testAppId),
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(commands.Strings()).To(BeEmpty())
}

func TestNewClientState_NameWithMultipleHyphens(t *testing.T) {
	g := NewWithT(t)

	crd := &resourcesv1alpha1.MaskinportenClient{
		ObjectMeta: metav1.ObjectMeta{
			Name:      "ttd-my-app",
			Namespace: "default",
		},
		Spec: resourcesv1alpha1.MaskinportenClientSpec{
			Scopes: testScopes,
		},
	}
	secret := createSecret("ttd-my-app")

	state, err := NewClientState(crd, nil, nil, secret, nil)
	g.Expect(err).NotTo(HaveOccurred())

	g.Expect(state.AppId).To(Equal("my-app"))
}

func TestReconcile_AddsFinalizer(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	// CRD without finalizer
	crd := createCrd()
	secret := createSecret("ttd-" + testAppId)

	state, err := NewClientState(crd, nil, nil, secret, nil)
	g.Expect(err).NotTo(HaveOccurred())

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}

func TestReconcile_AllChangesAtOnce(t *testing.T) {
	g := NewWithT(t)
	deps := newFixture()

	jwks, err := deps.crypto.CreateJwks(testCertSubj, deps.getNotAfter())
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	newScopes := []string{"altinn:new/scope.write"}
	crd := createCrd(WithFinalizer(), WithScopes(newScopes))
	secret := createSecret("ttd-" + testAppId)
	secretContent := &SecretStateContent{
		ClientId:  testClientId,
		Authority: "https://old.authority.no",
		Jwks:      jwks,
		Jwk:       jwks.Keys[0],
	}

	state, err := NewClientState(
		crd,
		&ClientResponse{ClientId: testClientId, Scopes: testScopes},
		publicJwks,
		secret,
		secretContent,
	)
	g.Expect(err).NotTo(HaveOccurred())

	// Advance clock to trigger rotation
	deps.clock.Advance(time.Hour * 24 * 24)

	commands, err := state.Reconcile(deps.context, deps.config, deps.crypto, deps.clock)
	g.Expect(err).NotTo(HaveOccurred())

	snapshot.Match(t, toCompactSnapshotJSON(commands), "", "json")
}
