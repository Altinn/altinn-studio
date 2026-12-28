//nolint:cyclop,gocyclo,maintidx,nilnil // The action, command and invariant switches read best flat; splitting them hides the model. Apply returns no client for commands other than a create.
package maskinporten

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"reflect"
	"slices"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/go-logr/logr"
	nooptrace "go.opentelemetry.io/otel/trace/noop"
	corev1 "k8s.io/api/core/v1"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/controller/controllerutil"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/operatorcontext"
	"altinn.studio/operator/internal/testutils"
)

// The lifecycle tests drive the Reconciler, the application layer the controller runs, through
// sequences of reconciles, failing calls and changes made by other actors, against an in-memory
// world of the MaskinportenClient, the Maskinporten API, the app secret and the app pods. They
// check invariants after every step, and that the controller converges once the changes stop.
//
// A script is a byte sequence: each byte selects an action, and some actions read the next
// byte as a parameter (see fuzzWorld.step). TestClientStateLifecycleScenarios runs named
// scripts. FuzzClientStateLifecycle starts from the same scripts and searches for new ones:
//
//	go test ./internal/maskinporten -run '^$' -fuzz FuzzClientStateLifecycle -fuzztime 5m
//
// The fuzzer minimizes a failing script and saves it under testdata/fuzz/FuzzClientStateLifecycle,
// where a plain `go test` replays it.
//
// The world implements the Reconciler's Effects: it carries out each command the way Kubernetes and
// the Maskinporten API respond to it. Around the real Reconciler it models only what the controller
// does: loading the MaskinportenClient for each reconcile, and the nightly rotation rollout
// (runRotationRollout).

type lifecycleScenario struct {
	name   string
	script []byte
}

var lifecycleScenarios = []lifecycleScenario{
	{"create", []byte{opReconcile, opReconcile}},
	{"forced rotation", []byte{opReconcile, opPodsLoadSecret, opSetRotateAnnotation, opReconcile, opReconcile}},
	{"rotation by age", []byte{opReconcile, opPodsLoadSecret, opAdvanceClock, advanceDays(25), opReconcile}},
	{"rotation fails at secret update", []byte{
		opReconcile, opPodsLoadSecret, opSetRotateAnnotation,
		opReconcileFailing, cmdUpdateSecretContent, opReconcile,
	}},
	{"forced rotation fails at annotation removal", []byte{
		opReconcile, opPodsLoadSecret, opSetRotateAnnotation,
		opReconcileFailing, cmdRemoveRotateAnnotation, opReconcile,
	}},
	{"forced rotations with a rollout between", []byte{
		opReconcile, opPodsLoadSecret, opSetRotateAnnotation, opReconcile,
		opAdvanceClock, advanceHours(3), opSetRotateAnnotation, opReconcile,
	}},
	{"create response lost, then delete", []byte{
		opReconcileAmbiguous, cmdCreateClientInApi, opReconcile, opDeleteCrd, opReconcile,
	}},
	{"scope and authority change fails", []byte{
		opReconcile, opSetScopes, 1, opToggleAuthority, opReconcileFailing, cmdUpdateClientInApi, opReconcile,
	}},
	{"secret wiped, then app deleted", []byte{
		opReconcile, opWipeSecretContent, opReconcile, opDeleteCrd, opDeleteSecret, opReconcile,
	}},
	{"keys replaced in portal", []byte{opReconcile, opPortalReplacesJwks, 0, opReconcile, opPodsLoadSecret}},
	{"client deleted in portal", []byte{opReconcile, opPodsLoadSecret, opPortalDeletesClient, opReconcile}},
	{"client deleted in portal, then app deleted", []byte{
		opReconcile, opPortalDeletesClient, opDeleteCrd, opReconcile,
	}},
	{"create, then status write fails", []byte{opReconcileFailing, cmdStatusUpdate}},
	{"secret settings emptied", []byte{opReconcile, opClearSecretSettings, opReconcile}},
	{"secret settings emptied, then app deleted", []byte{opReconcile, opClearSecretSettings, opDeleteCrd}},
	{"app deleted while another finalizer holds the CRD", []byte{
		opAddForeignFinalizer, opReconcile, opDeleteCrd, opReconcile, opReconcile,
	}},
	{"secret settings lost while scopes change", []byte{opReconcile, opWipeSecretContent, opSetScopes, 1, opReconcile}},
	{"secret settings lost while scopes change, then the scope update fails", []byte{
		opReconcile, opPodsLoadSecret, opWipeSecretContent, opSetScopes, 1,
		opReconcileFailingSecond, cmdUpdateClientInApi, opPodsLoadSecret, opReconcile,
	}},
	{"forced rotation requested before the client exists", []byte{opSetRotateAnnotation, opReconcile}},
	{"create fails between client and key upload", []byte{opReconcilePartial, cmdCreateClientInApi, opReconcile}},
	{"duplicate created, then app deleted without a known client", []byte{
		opReconcileFailing, cmdStatusUpdate, opPortalCreatesDuplicate, opWipeSecretContent, opDeleteCrd,
	}},
	{"scope change with rotation fails between scopes and keys", []byte{
		opReconcile, opPodsLoadSecret, opSetScopes, 1, opSetRotateAnnotation,
		opReconcilePartial, cmdUpdateClientInApi, opReconcile,
	}},
	{"scopes in another order than the API keeps them", []byte{opSetScopes, 3, opReconcile, opReconcile}},
	{"API drops the expired previous key", []byte{
		opReconcile, opPodsLoadSecret, opAdvanceClock, advanceDays(25), opReconcile,
		opAdvanceClock, advanceDays(6), opApiDropsExpiredKeys, opReconcile,
	}},
	{"keys emptied in portal after the previous key expired", []byte{
		opReconcile, opAdvanceClock, advanceDays(25), opReconcile,
		opAdvanceClock, advanceDays(6), opPortalReplacesJwks, 1, opReconcile,
	}},
	{"rotation after the active key expired", []byte{opReconcile, opAdvanceClock, advanceDays(35), opReconcile}},
}

func TestClientStateLifecycleScenarios(t *testing.T) {
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	for _, s := range lifecycleScenarios {
		t.Run(s.name, func(t *testing.T) {
			w := runLifecycleScript(t, opCtx, s.script)
			if w.faultMisses > 0 {
				t.Errorf("%d failing reconciles had nothing of their kind to fail", w.faultMisses)
			}
		})
	}
}

func FuzzClientStateLifecycle(f *testing.F) {
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	for _, s := range lifecycleScenarios {
		f.Add(s.script)
	}
	f.Fuzz(func(t *testing.T, script []byte) {
		runLifecycleScript(t, opCtx, script)
	})
}

func runLifecycleScript(t *testing.T, opCtx *operatorcontext.Context, script []byte) *fuzzWorld {
	t.Helper()
	w := newFuzzWorld(t, opCtx)
	for i := 0; i < len(script) && i < fuzzMaxScriptLen; i++ {
		op := script[i] % opCount
		var param byte
		if opTakesParam(op) && i+1 < len(script) {
			i++
			param = script[i]
		}
		w.step(op, param)
	}
	w.checkConverges()
	if testing.Verbose() {
		t.Logf("trace:\n  %s", strings.Join(w.trace, "\n  "))
	}
	return w
}

const fuzzMaxScriptLen = 64

// Actions. They are byte constants so scenarios read as scripts.
const (
	opReconcile              byte = iota // the controller reconciles and every call succeeds
	opReconcileFailing                   // the command of kind param fails; it and later commands have no effect
	opReconcileAmbiguous                 // the command of kind param takes effect, but the controller sees an error
	opAdvanceClock                       // time passes (see advanceHours and advanceDays)
	opSetScopes                          // the scopes change in Studio
	opToggleAuthority                    // the operator config changes the Maskinporten authority URL
	opSetRotateAnnotation                // someone requests a forced JWK rotation
	opDeleteCrd                          // the MaskinportenClient is deleted (the app is undeployed)
	opRecreateCrd                        // the app is deployed again after deletion
	opWipeSecretContent                  // the app secret is applied again without the Maskinporten settings
	opDeleteSecret                       // the app secret is deleted (for example by a Flux prune)
	opRecreateSecret                     // the app secret is created again, empty
	opPortalReplacesJwks                 // someone replaces the client's keys in the self-service portal
	opPortalDeletesClient                // someone deletes the client in the self-service portal
	opPodsLoadSecret                     // app pods load the current secret, by re-reading it or restarting
	opClearSecretSettings                // the secret's Maskinporten settings are replaced with empty ones
	opAddForeignFinalizer                // another controller adds its finalizer to the CRD
	opRemoveForeignFinalizer             // the other controller removes its finalizer
	opReconcilePartial                   // the command of kind param fails after the first of its two API calls
	opPortalCreatesDuplicate             // someone creates another client with the app's name in the portal
	opReconcileFailingSecond             // like opReconcileFailing, for the second command of kind param
	opApiDropsExpiredKeys                // the API drops the client's expired keys
	opCount
)

func opTakesParam(op byte) bool {
	switch op {
	case opReconcileFailing, opReconcileAmbiguous, opReconcilePartial, opReconcileFailingSecond,
		opAdvanceClock, opSetScopes, opPortalReplacesJwks:
		return true
	}
	return false
}

// Command kinds, the parameter of the failing reconcile actions. A failure hits the first command of
// the kind, or the second with opReconcileFailingSecond. Only UpdateClientInApi can occur twice in a
// command list.
const (
	cmdAddFinalizer byte = iota
	cmdCreateClientInApi
	cmdUpdateClientInApi
	cmdUpdateSecretContent
	cmdDeleteClientInApi
	cmdDeleteSecretContent
	cmdRemoveRotateAnnotation
	cmdRemoveFinalizer
	cmdStatusUpdate // not a command: the status write fails
	failKindCount
)

var fuzzKindNames = [failKindCount]string{
	cmdAddFinalizer:           "add-finalizer",
	cmdCreateClientInApi:      "create-client",
	cmdUpdateClientInApi:      "update-client",
	cmdUpdateSecretContent:    "write-secret",
	cmdDeleteClientInApi:      "delete-client",
	cmdDeleteSecretContent:    "remove-secret-settings",
	cmdRemoveRotateAnnotation: "remove-rotate-annotation",
	cmdRemoveFinalizer:        "remove-finalizer",
	cmdStatusUpdate:           "status-write",
}

// clockAdvance decodes the parameter of opAdvanceClock: below 128 it is 1 to 24 hours,
// otherwise 0 to 39 days and an hour.
func clockAdvance(param byte) time.Duration {
	if param < 128 {
		return time.Duration(param%24+1) * time.Hour
	}
	return time.Duration(param%40)*24*time.Hour + time.Hour
}

func advanceHours(h byte) byte { return h - 1 }

func advanceDays(d byte) byte { return 160 + d } // 160 % 40 == 0

var fuzzScopeSets = [][]string{
	{"altinn:test/scope.read"},
	{"altinn:test/scope.read", "altinn:test/scope.write"},
	nil,
	{"altinn:test/scope.write", "altinn:test/scope.read"},
}

const fuzzAltAuthority = "https://alt.test.maskinporten.no"

const fuzzForeignFinalizer = "example.com/other"

// fuzzKeySizeBits keeps key generation fast. Key material is irrelevant to the state machine.
const fuzzKeySizeBits = 1024

var (
	errFuzzInjected          = errors.New("injected failure")
	errFuzzSecretNotFound    = errors.New("secret not found")
	errFuzzCrdNotFound       = errors.New("MaskinportenClient not found")
	errFuzzApiClientNotFound = errors.New("client not found")
	errFuzzConflict          = errors.New("conflict: the object has been modified")
	errFuzzExpiredKey        = errors.New("HTTP 400: a key's expiry must be between now and 1826 days ahead")
)

type fuzzApiClient struct {
	jwks   *crypto.Jwks // public keys only
	name   string
	scopes []string
}

type fuzzWorld struct {
	t      *testing.T
	opCtx  *operatorcontext.Context
	clock  *opclock.FakeClock
	crypto *crypto.CryptoService
	cfg    *config.Config

	crd    *resourcesv1alpha1.MaskinportenClient // nil once removed from the cluster
	secret *corev1.Secret                        // nil when the app secret doesn't exist
	api    map[string]*fuzzApiClient             // Maskinporten self-service API, by client ID

	// podsKeyId is the key ID app pods sign with, from the secret they last loaded ("" = none).
	podsKeyId              string
	lastRolloutFingerprint string

	trace []string

	nextId int
	// podsKeyTrusted is false once something outside the controller invalidated podsKeyId,
	// such as losing the secret or changing the client in the portal.
	podsKeyTrusted bool
	// duplicatesByOthers is set once someone outside the operator created a client with the app's name.
	duplicatesByOthers bool

	fault fuzzFault // the failure the current reconcile injects
	// faultMisses counts failing reconcile actions whose fault never struck.
	faultMisses int
	// crdVersion is the ResourceVersion Kubernetes last gave the MaskinportenClient.
	crdVersion int
}

func newFuzzWorld(t *testing.T, opCtx *operatorcontext.Context) *fuzzWorld {
	t.Helper()
	clock := opclock.NewFakeClockAt(time.Date(2024, 1, 1, 0, 0, 0, 0, time.UTC))
	w := &fuzzWorld{
		t:     t,
		opCtx: opCtx,
		clock: clock,
		crypto: crypto.NewService(
			clock,
			testutils.NewDeterministicRand(),
			crypto.DefaultX509SignatureAlgo,
			fuzzKeySizeBits,
		),
		cfg: &config.Config{
			MaskinportenApi: config.MaskinportenApiConfig{AuthorityUrl: testAuthority},
			MaskinportenController: config.MaskinportenControllerConfig{
				JwkRotationThreshold: 23 * 24 * time.Hour,
				JwkExpiry:            30 * 24 * time.Hour,
			},
		},
		crd:    createCrd(),
		secret: createSecret("ttd-" + testAppId),
		api:    map[string]*fuzzApiClient{},
	}
	return w
}

func (w *fuzzWorld) logf(format string, args ...any) {
	w.trace = append(w.trace, fmt.Sprintf(format, args...))
}

func (w *fuzzWorld) failf(format string, args ...any) {
	w.t.Helper()
	w.t.Fatalf(
		"%s\n\ntrace:\n  %s\n\nworld:\n%s",
		fmt.Sprintf(format, args...),
		strings.Join(w.trace, "\n  "),
		w.describe(),
	)
}

func (w *fuzzWorld) clientName() string {
	return GetFullClientName(w.opCtx, testAppId)
}

func (w *fuzzWorld) step(op byte, param byte) {
	switch op {
	case opReconcile, opReconcileFailing, opReconcileAmbiguous, opReconcilePartial, opReconcileFailingSecond:
		before := w.snapshotSafety()
		if err := w.reconcile(op, param); err != nil {
			// Mid-script observe errors can be transient; checkConverges fails on stuck states.
			w.logf("  tolerated mid-script")
		}
		w.checkReconcileStepSafety(before)

	case opAdvanceClock:
		d := clockAdvance(param)
		from := w.clock.Now()
		w.clock.Advance(d)
		w.logf("clock +%s", d)
		if crossesRolloutHour(from, w.clock.Now()) {
			w.runRotationRollout()
		}

	case opSetScopes:
		if w.crd != nil {
			w.crd.Spec.Scopes = slices.Clone(fuzzScopeSets[int(param)%len(fuzzScopeSets)])
			w.logf("scopes := %v", w.crd.Spec.Scopes)
		}

	case opToggleAuthority:
		if w.cfg.MaskinportenApi.AuthorityUrl == testAuthority {
			w.cfg.MaskinportenApi.AuthorityUrl = fuzzAltAuthority
		} else {
			w.cfg.MaskinportenApi.AuthorityUrl = testAuthority
		}
		w.logf("authority := %s", w.cfg.MaskinportenApi.AuthorityUrl)

	case opSetRotateAnnotation:
		// Assumption: a forced rotation is requested only once the pods use the current secret,
		// that is, after the previous rotation reached them. Two rotations before the pods load
		// the secret drop the key they sign with, since Maskinporten keeps the newest two keys.
		if w.crd != nil && (w.podsKeyId == "" || w.podsKeyId == w.secretActiveKeyId()) {
			if w.crd.Annotations == nil {
				w.crd.Annotations = map[string]string{}
			}
			w.crd.Annotations[AnnotationRotateJwk] = "true"
			w.logf("annotate rotate-jwk=true")
		}

	case opDeleteCrd:
		if w.crd != nil && w.crd.DeletionTimestamp == nil {
			now := metav1.NewTime(w.clock.Now())
			w.crd.DeletionTimestamp = &now
			if len(w.crd.Finalizers) == 0 {
				w.crd = nil // no finalizer: Kubernetes removes it right away
			}
			w.logf("delete CRD")
		}

	case opRecreateCrd:
		if w.crd == nil {
			w.crd = createCrd()
			w.logf("recreate CRD")
		}

	case opWipeSecretContent:
		if w.secret != nil {
			DeleteSecretStateContent(w.secret)
			w.podsKeyTrusted = false
			w.logf("wipe secret content")
		}

	case opDeleteSecret:
		if w.secret != nil {
			w.secret = nil
			w.podsKeyTrusted = false
			w.logf("delete secret")
		}

	case opRecreateSecret:
		if w.secret == nil {
			w.secret = createSecret("ttd-" + testAppId)
			w.logf("recreate secret")
		}

	case opPortalReplacesJwks:
		for _, id := range w.clientIdsByName() {
			c := w.api[id]
			if param%2 == 0 {
				c.jwks = w.mustCreatePublicJwks()
			} else {
				c.jwks = &crypto.Jwks{Keys: []*crypto.Jwk{}}
			}
			w.podsKeyTrusted = false
			w.logf("portal sets keys of %s to %v", id, fuzzKeyIds(c.jwks))
		}

	case opPortalDeletesClient:
		for _, id := range w.clientIdsByName() {
			delete(w.api, id)
			w.podsKeyTrusted = false
			w.logf("portal deletes %s", id)
		}

	case opPodsLoadSecret:
		w.loadSecretInPods("pods load secret")

	case opAddForeignFinalizer:
		if w.crd != nil && w.crd.DeletionTimestamp == nil && controllerutil.AddFinalizer(w.crd, fuzzForeignFinalizer) {
			w.logf("add foreign finalizer")
		}

	case opRemoveForeignFinalizer:
		if w.crd != nil && controllerutil.RemoveFinalizer(w.crd, fuzzForeignFinalizer) {
			w.logf("remove foreign finalizer")
			if w.crd.DeletionTimestamp != nil && len(w.crd.Finalizers) == 0 {
				w.crd = nil
			}
		}

	case opPortalCreatesDuplicate:
		if len(w.clientIdsByName()) > 0 {
			w.nextId++
			id := fmt.Sprintf("client-%d", w.nextId)
			w.api[id] = &fuzzApiClient{name: w.clientName(), jwks: &crypto.Jwks{Keys: []*crypto.Jwk{}}}
			w.duplicatesByOthers = true
			w.logf("portal creates duplicate %s", id)
		}

	case opApiDropsExpiredKeys:
		for _, id := range w.clientIdsByName() {
			c := w.api[id]
			if c.jwks == nil {
				continue
			}
			if unexpired := c.jwks.Unexpired(w.clock.Now()); len(unexpired.Keys) < len(c.jwks.Keys) {
				c.jwks = unexpired
				w.logf("API drops expired keys of %s, keeps %v", id, fuzzKeyIds(c.jwks))
			}
		}

	case opClearSecretSettings:
		// Only once the operator manages the app (the CRD has its finalizer). Settings written before
		// or after that aren't the operator's to remove.
		if w.secret != nil && w.crd != nil && controllerutil.ContainsFinalizer(w.crd, FinalizerName) {
			if err := (&SecretStateContent{}).SerializeTo(w.secret); err != nil {
				w.failf("serialize empty secret content: %v", err)
			}
			w.podsKeyTrusted = false
			w.logf("clear secret settings")
		}

	default:
		w.failf("unknown op %d", op)
	}

	w.checkAlways()
}

func (w *fuzzWorld) secretActiveKeyId() string {
	if content := w.secretContent(); content != nil && content.Jwk != nil {
		return content.Jwk.KeyID()
	}
	return ""
}

func (w *fuzzWorld) loadSecretInPods(reason string) {
	w.podsKeyId = w.secretActiveKeyId()
	w.podsKeyTrusted = w.podsKeyId != "" && w.keyAccepted(w.secretContent(), w.podsKeyId)
	w.logf("%s, pods sign with %q", reason, w.podsKeyId)
}

// crossesRolloutHour reports whether the rotation rollout processor (daily at 02:00 UTC) ran in (from, to].
func crossesRolloutHour(from, to time.Time) bool {
	from = from.UTC()
	next := time.Date(from.Year(), from.Month(), from.Day(), maskinportenRotationRolloutHourUTC, 0, 0, 0, time.UTC)
	if !next.After(from) {
		next = next.Add(24 * time.Hour)
	}
	return !next.After(to.UTC())
}

// runRotationRollout mirrors processPendingMaskinportenRotationRollouts: when the secret carries a
// rotation fingerprint that hasn't been rolled out, the app Deployment restarts and pods load the secret.
func (w *fuzzWorld) runRotationRollout() {
	if w.crd == nil || w.secret == nil {
		return
	}
	fingerprint := w.secret.Annotations[AnnotationSecretVersion]
	if fingerprint == "" || fingerprint == w.lastRolloutFingerprint {
		return
	}
	w.lastRolloutFingerprint = fingerprint
	w.loadSecretInPods("rotation rollout")
}

// maskinportenRotationRolloutHourUTC mirrors the constant in the controller package.
const maskinportenRotationRolloutHourUTC = 2

// --- The world's cluster and Maskinporten API, behind the Reconciler's Effects ---

func (w *fuzzWorld) secretContent() *SecretStateContent {
	if w.secret == nil {
		return nil
	}
	content, err := DeserializeSecretStateContent(w.secret)
	if err != nil {
		w.failf("deserialize secret content: %v", err)
	}
	return content
}

func (w *fuzzWorld) getClient(id string) (*ClientResponse, *crypto.Jwks) {
	c, ok := w.api[id]
	if !ok {
		return nil, nil
	}
	name := c.name
	jwks := &crypto.Jwks{Keys: []*crypto.Jwk{}} // the API returns an empty set, never nil
	if c.jwks != nil {
		// Through JSON, as HttpApiClient decodes them.
		data, err := json.Marshal(c.jwks)
		if err != nil {
			w.failf("marshal API keys: %v", err)
		}
		if err := json.Unmarshal(data, jwks); err != nil {
			w.failf("unmarshal API keys: %v", err)
		}
	}
	// The API keeps scopes in its own order, not the order they were sent in.
	scopes := slices.Sorted(slices.Values(c.scopes))
	return &ClientResponse{ClientId: id, ClientName: &name, Scopes: scopes}, jwks
}

func (w *fuzzWorld) clientIdsByName() []string {
	var ids []string
	for id, c := range w.api {
		if c.name == w.clientName() {
			ids = append(ids, id)
		}
	}
	slices.Sort(ids)
	return ids
}

func isClientRegistered(crd *resourcesv1alpha1.MaskinportenClient) bool {
	c := apimeta.FindStatusCondition(crd.Status.Conditions, ConditionTypeClientRegistered)
	return c != nil && c.Status == metav1.ConditionTrue
}

// fuzzFault is the failure a reconcile action injects into one command, or into the status write.
type fuzzFault struct {
	seen int  // commands of the kind seen so far in this reconcile
	op   byte // opReconcile (none) or one of the failing reconcile actions
	kind byte
	hit  bool // the fault has struck; later commands succeed
}

// strikes reports whether the fault hits the next command, or status write, of the kind.
func (w *fuzzWorld) strikes(kind byte) bool {
	f := &w.fault
	if f.hit || f.op == opReconcile || f.kind != kind {
		return false
	}
	f.seen++
	if f.op == opReconcileFailingSecond && f.seen < 2 {
		return false
	}
	f.hit = true
	return true
}

func commandKind(cmd *Command) byte {
	switch cmd.Data.(type) {
	case *AddFinalizerCommand:
		return cmdAddFinalizer
	case *CreateClientInApiCommand:
		return cmdCreateClientInApi
	case *UpdateClientInApiCommand:
		return cmdUpdateClientInApi
	case *UpdateSecretContentCommand:
		return cmdUpdateSecretContent
	case *DeleteClientInApiCommand:
		return cmdDeleteClientInApi
	case *DeleteSecretContentCommand:
		return cmdDeleteSecretContent
	case *RemoveRotateAnnotationCommand:
		return cmdRemoveRotateAnnotation
	case *RemoveFinalizerCommand:
		return cmdRemoveFinalizer
	}
	return failKindCount
}

// fuzzEffects carries out the Reconciler's commands against the world, the way Kubernetes and the
// Maskinporten self-service API respond to them. Reads see the world as it is: they never lag behind
// a write the way controller-runtime's cache can.
type fuzzEffects struct{ w *fuzzWorld }

func (e fuzzEffects) GetAppSecret(_ context.Context, namespace string, appId string) (*corev1.Secret, error) {
	if namespace != e.w.crd.Namespace || appId != testAppId {
		e.w.failf("app secret looked up in namespace %q for app %q", namespace, appId)
	}
	if e.w.secret == nil {
		return nil, nil
	}
	return e.w.secret.DeepCopy(), nil
}

func (e fuzzEffects) GetAllClients(context.Context) ([]ClientResponse, error) {
	ids := make([]string, 0, len(e.w.api))
	for id := range e.w.api {
		ids = append(ids, id)
	}
	slices.Sort(ids)
	clients := make([]ClientResponse, 0, len(ids))
	for _, id := range ids {
		c, _ := e.w.getClient(id)
		clients = append(clients, *c)
	}
	return clients, nil
}

func (e fuzzEffects) GetClient(_ context.Context, clientId string) (*ClientResponse, *crypto.Jwks, error) {
	c, jwks := e.w.getClient(clientId)
	if c == nil {
		return nil, nil, fmt.Errorf("%w: %s", ErrClientNotFound, clientId)
	}
	return c, jwks, nil
}

func (e fuzzEffects) WriteStatus(_ context.Context, crd *resourcesv1alpha1.MaskinportenClient) error {
	w := e.w
	if w.crd == nil {
		return errFuzzCrdNotFound
	}
	if crd.ResourceVersion != w.crd.ResourceVersion {
		w.logf("  write status: conflict")
		return errFuzzConflict
	}
	struck := w.strikes(cmdStatusUpdate)
	if struck && w.fault.op != opReconcileAmbiguous {
		w.logf("  write status: failed")
		return errFuzzInjected
	}
	w.crd.Status = *crd.Status.DeepCopy()
	w.bumpCrdVersion()
	if struck {
		w.logf("  write status: done, but the response is lost")
		return errFuzzInjected
	}
	crd.ResourceVersion = w.crd.ResourceVersion
	w.logf("  write status")
	return nil
}

// bumpCrdVersion gives the stored MaskinportenClient a new ResourceVersion, as Kubernetes does on every write.
func (w *fuzzWorld) bumpCrdVersion() {
	if w.crd != nil {
		w.crdVersion++
		w.crd.ResourceVersion = strconv.Itoa(w.crdVersion)
	}
}

func isCrdCommand(cmd *Command) bool {
	switch cmd.Data.(type) {
	case *AddFinalizerCommand, *RemoveRotateAnnotationCommand, *RemoveFinalizerCommand:
		return true
	}
	return false
}

func (e fuzzEffects) Apply(_ context.Context, state *ClientState, cmd *Command) (*ClientResponse, error) {
	w := e.w
	name := reflect.TypeOf(cmd.Data).Elem().Name()
	crdWrite := isCrdCommand(cmd)
	switch cmd.Data.(type) {
	case *UpdateSecretContentCommand, *DeleteSecretContentCommand:
		if state.Secret.Manifest == nil {
			w.failf("%s without the app secret: the controller exits on this assertion", name)
		}
	}
	if crdWrite && state.Crd.ResourceVersion != w.crd.ResourceVersion {
		// Kubernetes rejects a write of an object read before its last change.
		w.logf("  %s: conflict", name)
		return nil, errFuzzConflict
	}
	if !w.strikes(commandKind(cmd)) {
		resp, err := w.apply(cmd)
		if err != nil {
			w.logf("  %s: %v", name, err)
			return nil, err
		}
		if crdWrite && w.crd != nil {
			w.bumpCrdVersion()
			state.Crd.ResourceVersion = w.crd.ResourceVersion // the client updates the object it sent
		}
		w.logf("  %s", name)
		return resp, nil
	}
	switch w.fault.op {
	case opReconcileAmbiguous:
		if _, err := w.apply(cmd); err != nil {
			w.logf("  %s: %v", name, err)
			return nil, err
		}
		if crdWrite {
			w.bumpCrdVersion() // the object the controller holds keeps its old ResourceVersion
		}
		w.logf("  %s: done, but the response is lost", name)
	case opReconcilePartial:
		w.applyFirstCall(cmd)
		w.logf("  %s: failed partway", name)
	default:
		w.logf("  %s: failed", name)
	}
	return nil, errFuzzInjected
}

// applyFirstCall applies the first of the two API calls a command makes. CreateClient posts the
// client and then uploads its keys; UpdateClientInApi puts the scopes and then uploads keys.
func (w *fuzzWorld) applyFirstCall(cmd *Command) {
	switch data := cmd.Data.(type) {
	case *CreateClientInApiCommand:
		id := w.addApiClient(data.Api.Req, &crypto.Jwks{Keys: []*crypto.Jwk{}})
		w.logf("  created %s without keys", id)
	case *UpdateClientInApiCommand:
		if c, ok := w.api[data.Api.ClientId]; ok && data.Api.Req != nil && data.Api.Jwks != nil {
			c.scopes = slices.Clone(data.Api.Req.Scopes)
			w.logf("  updated scopes of %s, not its keys", data.Api.ClientId)
		}
	}
}

func (w *fuzzWorld) checkPublic(jwks *crypto.Jwks) {
	if jwks == nil {
		return
	}
	for _, k := range jwks.Keys {
		if !k.IsPublic() {
			w.failf("private key %s uploaded to Maskinporten API", k.KeyID())
		}
	}
}

// hasExpiredKey reports whether the API rejects jwks for a key that has expired.
func (w *fuzzWorld) hasExpiredKey(jwks *crypto.Jwks) bool {
	return jwks != nil && slices.ContainsFunc(jwks.Keys, func(k *crypto.Jwk) bool {
		return k.ExpiredAt(w.clock.Now())
	})
}

func (w *fuzzWorld) addApiClient(req *AddClientRequest, jwks *crypto.Jwks) string {
	w.nextId++
	id := fmt.Sprintf("client-%d", w.nextId)
	c := &fuzzApiClient{jwks: jwks}
	if req != nil {
		if req.ClientName != nil {
			c.name = *req.ClientName
		}
		c.scopes = slices.Clone(req.Scopes)
	}
	w.api[id] = c
	return id
}

// apply carries out one command against the world. For a create it returns the created client.
func (w *fuzzWorld) apply(cmd *Command) (*ClientResponse, error) {
	switch data := cmd.Data.(type) {
	case *AddFinalizerCommand:
		if !controllerutil.AddFinalizer(w.crd, FinalizerName) {
			w.failf("AddFinalizerCommand while the finalizer is present: the controller exits on this assertion")
		}
		return nil, nil

	case *CreateClientInApiCommand:
		w.checkPublic(data.Api.Jwks)
		if w.hasExpiredKey(data.Api.Jwks) {
			// HttpApiClient creates the client before it uploads the keys.
			id := w.addApiClient(data.Api.Req, &crypto.Jwks{Keys: []*crypto.Jwk{}})
			w.logf("  created %s without keys", id)
			return nil, errFuzzExpiredKey
		}
		id := w.addApiClient(data.Api.Req, data.Api.Jwks)
		return &ClientResponse{ClientId: id}, nil

	case *UpdateClientInApiCommand:
		c, ok := w.api[data.Api.ClientId]
		if !ok {
			return nil, errFuzzApiClientNotFound
		}
		if data.Api.Req != nil {
			c.scopes = slices.Clone(data.Api.Req.Scopes)
		}
		if data.Api.Jwks != nil {
			w.checkPublic(data.Api.Jwks)
			if w.hasExpiredKey(data.Api.Jwks) {
				return nil, errFuzzExpiredKey // after the scopes, which a separate call updates
			}
			c.jwks = data.Api.Jwks
		}
		return nil, nil

	case *UpdateSecretContentCommand:
		if data.SecretContent.ClientId == "" {
			w.failf("UpdateSecretContentCommand without client ID: the controller exits on this assertion")
		}
		if w.secret == nil {
			return nil, errFuzzSecretNotFound
		}
		if data.RotationFingerprint != "" {
			if w.secret.Annotations == nil {
				w.secret.Annotations = map[string]string{}
			}
			w.secret.Annotations[AnnotationSecretVersion] = data.RotationFingerprint
		}
		if err := data.SecretContent.SerializeTo(w.secret); err != nil {
			w.failf("serialize secret content: %v", err)
		}
		return nil, nil

	case *DeleteClientInApiCommand:
		if _, ok := w.api[data.ClientId]; !ok {
			return nil, errFuzzApiClientNotFound // the API answers 404, which HttpApiClient doesn't map to ErrClientNotFound
		}
		delete(w.api, data.ClientId)
		return nil, nil

	case *DeleteSecretContentCommand:
		if w.secret != nil { // a missing secret is not an error
			DeleteSecretStateContent(w.secret)
		}
		return nil, nil

	case *RemoveRotateAnnotationCommand:
		delete(w.crd.Annotations, AnnotationRotateJwk)
		return nil, nil

	case *RemoveFinalizerCommand:
		if !controllerutil.RemoveFinalizer(w.crd, FinalizerName) {
			w.failf("RemoveFinalizerCommand while the finalizer is absent: the controller exits on this assertion")
		}
		if w.crd.DeletionTimestamp != nil && len(w.crd.Finalizers) == 0 {
			w.crd = nil // Kubernetes removes it once the last finalizer is gone
		}
		return nil, nil
	}
	w.failf("unhandled command %T", cmd.Data)
	return nil, nil
}

// --- Reconciles: the controller loads the MaskinportenClient and runs the Reconciler ---

func (w *fuzzWorld) reconciler() *Reconciler {
	tracer := nooptrace.NewTracerProvider().Tracer("")
	return NewReconciler(fuzzEffects{w}, w.opCtx, w.crypto, w.clock, tracer)
}

func (w *fuzzWorld) context() context.Context {
	return logr.NewContext(context.Background(), logr.Discard())
}

// request is what the controller passes the Reconciler: the MaskinportenClient as it loaded it.
func (w *fuzzWorld) request() Request {
	return Request{Instance: w.crd.DeepCopy(), AppId: testAppId}
}

// reconcile runs one controller reconcile, with the fault the action injects. It returns the
// Reconciler's error, unless the injected fault caused it.
func (w *fuzzWorld) reconcile(op byte, failKind byte) error {
	if w.crd == nil {
		if op != opReconcile {
			w.faultMisses++ // there is no reconcile for the fault to strike
		}
		return nil // instance not found: nothing to do
	}
	w.fault = fuzzFault{op: op, kind: failKind % failKindCount}
	switch op {
	case opReconcileFailing:
		w.logf("reconcile, %s fails", fuzzKindNames[w.fault.kind])
	case opReconcileFailingSecond:
		w.logf("reconcile, the second %s fails", fuzzKindNames[w.fault.kind])
	case opReconcileAmbiguous:
		w.logf("reconcile, %s loses its response", fuzzKindNames[w.fault.kind])
	case opReconcilePartial:
		w.logf("reconcile, %s fails partway", fuzzKindNames[w.fault.kind])
	default:
		w.logf("reconcile")
	}
	err := w.reconciler().Reconcile(w.context(), w.cfg, w.request())
	if op != opReconcile && !w.fault.hit {
		w.faultMisses++
		w.logf("  nothing of the kind to fail")
	}
	w.fault = fuzzFault{}
	if err != nil {
		if _, ok := errors.AsType[*MissingSecretError](err); ok {
			w.logf("  secret missing, requeue")
			return nil
		}
		w.logf("  error: %v", err)
		if errors.Is(err, errFuzzInjected) {
			return nil
		}
		return err
	}
	w.checkNothingLeft()
	return nil
}

// checkNothingLeft checks that a reconcile where every call succeeded left nothing to do.
// Otherwise the remaining work waits for the next periodic reconcile, a day later.
func (w *fuzzWorld) checkNothingLeft() {
	w.t.Helper()
	if w.crd == nil {
		return
	}
	state, err := w.reconciler().fetchState(w.context(), w.request())
	if err != nil {
		return
	}
	commands, err := state.Reconcile(w.opCtx, w.cfg, w.crypto, w.clock)
	if err != nil {
		w.failf("Reconcile returned error: %v", err)
	}
	if len(commands) > 0 {
		w.failf("a reconcile where every command succeeded left work: %v", commands.Strings())
	}
}

// --- Invariants ---

func fuzzKeyIds(jwks *crypto.Jwks) []string {
	if jwks == nil {
		return nil
	}
	ids := make([]string, 0, len(jwks.Keys))
	for _, k := range jwks.Keys {
		ids = append(ids, k.KeyID())
	}
	slices.Sort(ids)
	return ids
}

// keyAccepted reports whether Maskinporten accepts keyId for the client the secret points at.
// It doesn't accept a key that has expired.
func (w *fuzzWorld) keyAccepted(content *SecretStateContent, keyId string) bool {
	if content == nil || content.ClientId == "" {
		return false
	}
	c, ok := w.api[content.ClientId]
	if !ok {
		return false
	}
	return slices.Contains(fuzzKeyIds(c.jwks.Unexpired(w.clock.Now())), keyId)
}

type fuzzSafety struct {
	secretKeyOk bool // a pod starting now would sign with a key Maskinporten accepts
	podsKeyOk   bool // running pods sign with a key Maskinporten accepts
	hadContent  bool
	deleting    bool
}

func (w *fuzzWorld) snapshotSafety() fuzzSafety {
	content := w.secretContent()
	s := fuzzSafety{
		hadContent: content != nil,
		deleting:   w.crd == nil || w.crd.DeletionTimestamp != nil,
	}
	if content != nil && content.Jwk != nil {
		s.secretKeyOk = w.keyAccepted(content, content.Jwk.KeyID())
	}
	if w.podsKeyId != "" && w.podsKeyTrusted {
		s.podsKeyOk = w.keyAccepted(content, w.podsKeyId)
	}
	return s
}

// checkReconcileStepSafety checks that a reconcile, even one interrupted midway,
// never breaks authentication that worked before it.
func (w *fuzzWorld) checkReconcileStepSafety(before fuzzSafety) {
	w.t.Helper()
	if before.deleting {
		return // tearing down is allowed to break authentication
	}
	after := w.snapshotSafety()
	if after.deleting {
		return
	}
	if before.secretKeyOk && !after.secretKeyOk {
		w.failf("reconcile step made the secret's active key unusable with Maskinporten")
	}
	if before.podsKeyOk && w.podsKeyTrusted && !after.podsKeyOk {
		w.failf("reconcile step removed the key running app pods sign with (%s) from Maskinporten", w.podsKeyId)
	}
}

// checkAlways holds in every state.
func (w *fuzzWorld) checkAlways() {
	w.t.Helper()
	if ids := w.clientIdsByName(); len(ids) > 1 && !w.duplicatesByOthers {
		w.failf("duplicate Maskinporten clients for app: %v", ids)
	}
}

// checkConverges stops all disturbances and lets the controller run. It must reach a fixpoint
// where the world is consistent.
func (w *fuzzWorld) checkConverges() {
	w.t.Helper()
	w.logf("--- converge ---")
	const maxReconciles = 6
	for i := 0; ; i++ {
		if w.crd == nil {
			break
		}
		if w.crd.DeletionTimestamp != nil && !controllerutil.ContainsFinalizer(w.crd, FinalizerName) {
			// Only another finalizer holds the CRD. The controller must leave it alone.
			if err := w.reconcile(opReconcile, 0); err != nil {
				w.failf("controller stuck: %v", err)
			}
			w.crd = nil
			w.logf("other finalizer removed")
			break
		}
		if w.secret == nil && w.crd.DeletionTimestamp == nil {
			return // waiting for the app secret; nothing to converge on
		}
		state, err := w.reconciler().fetchState(w.context(), w.request())
		if errors.Is(err, ErrDuplicateClientName) && w.crd.DeletionTimestamp == nil && i < maxReconciles {
			// Someone created a duplicate and the operator can't tell which client is the app's.
			// Apply the manual fix: remove the extra clients. Deletion must not need it.
			for _, id := range w.clientIdsByName()[1:] {
				delete(w.api, id)
			}
			w.logf("manual fix: remove duplicate clients")
			continue
		}
		if errors.Is(err, ErrClientNotFound) && w.crd.DeletionTimestamp == nil && i < maxReconciles {
			// The client was deleted in the portal. The controller doesn't recover by itself;
			// apply the manual fix from docs/maintenance.md, then the controller must recover.
			DeleteSecretStateContent(w.secret)
			w.podsKeyTrusted = false
			w.logf("manual fix: remove Maskinporten settings from the secret")
			continue
		}
		if err != nil {
			w.failf("controller stuck: %v", err)
		}
		commands, err := state.Reconcile(w.opCtx, w.cfg, w.crypto, w.clock)
		if err != nil {
			w.failf("Reconcile returned error: %v", err)
		}
		if len(commands) == 0 {
			if err := w.reconcile(opReconcile, 0); err != nil { // writes status
				w.failf("controller stuck: %v", err)
			}
			break
		}
		if i == maxReconciles {
			w.failf("no fixpoint after %d reconciles, still emitting %v", maxReconciles, commands.Strings())
		}
		before := w.snapshotSafety()
		if err := w.reconcile(opReconcile, 0); err != nil {
			w.failf("controller stuck: %v", err)
		}
		w.checkReconcileStepSafety(before)
		w.checkAlways()
	}

	ids := w.clientIdsByName()
	if w.crd == nil {
		// With duplicates created by others, deletion removes one client and logs the rest.
		if len(ids) != 0 && !w.duplicatesByOthers {
			w.failf("CRD is gone but Maskinporten clients remain: %v", ids)
		}
		if content := w.secretContent(); content != nil {
			w.failf("CRD is gone but secret still has Maskinporten content")
		}
		return
	}

	content := w.secretContent()
	now := w.clock.Now()
	if w.duplicatesByOthers && len(ids) > 1 && content != nil && slices.Contains(ids, content.ClientId) {
		ids = []string{content.ClientId} // the duplicates aren't the operator's; check the app's client
	}
	switch {
	case !controllerutil.ContainsFinalizer(w.crd, FinalizerName):
		w.failf("steady state without finalizer")
	case len(ids) != 1:
		w.failf("steady state with %d Maskinporten clients", len(ids))
	case content == nil:
		w.failf("steady state without secret content")
	case content.ClientId != ids[0]:
		w.failf("secret points at client %q, API has %q", content.ClientId, ids[0])
	case content.Authority != EnsureTrailingSlash(w.cfg.MaskinportenApi.AuthorityUrl):
		w.failf("secret authority %q, config %q", content.Authority, w.cfg.MaskinportenApi.AuthorityUrl)
	case !scopesEqual(w.api[ids[0]].scopes, w.crd.Spec.Scopes):
		w.failf("API scopes %v, CRD scopes %v", w.api[ids[0]].scopes, w.crd.Spec.Scopes)
	case !slices.Equal(fuzzKeyIds(w.api[ids[0]].jwks.Unexpired(now)), fuzzKeyIds(content.Jwks.Unexpired(now))):
		w.failf("API keys %v, secret keys %v, expired ones left out", fuzzKeyIds(w.api[ids[0]].jwks.Unexpired(now)),
			fuzzKeyIds(content.Jwks.Unexpired(now)))
	case content.Jwk == nil || !w.keyAccepted(content, content.Jwk.KeyID()):
		w.failf("secret's active key is not accepted by Maskinporten")
	case w.crd.Annotations[AnnotationRotateJwk] == "true":
		w.failf("rotate annotation still present in steady state")
	case content.Jwk != nil && !w.keyFresh(content.Jwk):
		w.failf("secret's active key %s is due for rotation in steady state", content.Jwk.KeyID())
	case w.crd.Status.ClientId != content.ClientId:
		w.failf("status has client %q, secret has %q", w.crd.Status.ClientId, content.ClientId)
	case w.crd.Status.ActiveKeyExpiresAt == nil ||
		!w.crd.Status.ActiveKeyExpiresAt.Equal(&metav1.Time{Time: content.Jwk.Certificates()[0].NotAfter}):
		w.failf("status has the active key expire at %v, the secret's active key expires at %v",
			w.crd.Status.ActiveKeyExpiresAt, content.Jwk.Certificates()[0].NotAfter)
	case !isClientRegistered(w.crd):
		w.failf("steady state without the ClientRegistered condition")
	case !apimeta.IsStatusConditionTrue(w.crd.Status.Conditions, ConditionTypeSecretSynced):
		w.failf("steady state without the SecretSynced condition")
	case !apimeta.IsStatusConditionTrue(w.crd.Status.Conditions, ConditionTypeReady):
		w.failf("steady state that isn't Ready")
	}
}

// keyFresh reports whether a key is younger than the rotation threshold and more than a day from expiry.
func (w *fuzzWorld) keyFresh(key *crypto.Jwk) bool {
	cert := key.Certificates()[0]
	now := w.clock.Now()
	return cert.NotAfter.Sub(now) > 24*time.Hour &&
		now.Sub(cert.NotBefore) < w.cfg.MaskinportenController.JwkRotationThreshold
}

func (w *fuzzWorld) mustCreatePublicJwks() *crypto.Jwks {
	jwks, err := w.crypto.CreateJwks(testCertSubj, w.clock.Now().Add(30*24*time.Hour))
	if err != nil {
		w.failf("create JWKS: %v", err)
	}
	public, err := jwks.ToPublic()
	if err != nil {
		w.failf("public JWKS: %v", err)
	}
	return public
}

func (w *fuzzWorld) describe() string {
	var b strings.Builder
	if w.crd == nil {
		b.WriteString("  crd: <gone>\n")
	} else {
		fmt.Fprintf(&b, "  crd: deleting=%v finalizers=%v scopes=%v annotations=%v status.clientId=%q registered=%v\n",
			w.crd.DeletionTimestamp != nil, w.crd.Finalizers, w.crd.Spec.Scopes, w.crd.Annotations,
			w.crd.Status.ClientId, isClientRegistered(w.crd))
	}
	if w.secret == nil {
		b.WriteString("  secret: <none>\n")
	} else if c := w.secretContent(); c == nil {
		b.WriteString("  secret: <no content>\n")
	} else {
		active := ""
		if c.Jwk != nil {
			active = c.Jwk.KeyID()
		}
		fmt.Fprintf(
			&b,
			"  secret: clientId=%q authority=%q keys=%v active=%s\n",
			c.ClientId,
			c.Authority,
			fuzzKeyIds(c.Jwks),
			active,
		)
	}
	ids := make([]string, 0, len(w.api))
	for id := range w.api {
		ids = append(ids, id)
	}
	slices.Sort(ids)
	for _, id := range ids {
		c := w.api[id]
		fmt.Fprintf(&b, "  api %s: name=%q scopes=%v keys=%v\n", id, c.name, c.scopes, fuzzKeyIds(c.jwks))
	}
	fmt.Fprintf(&b, "  pods: key=%q trusted=%v\n", w.podsKeyId, w.podsKeyTrusted)
	fmt.Fprintf(
		&b,
		"  authority config: %s, clock: %s\n",
		w.cfg.MaskinportenApi.AuthorityUrl,
		w.clock.Now().Format(time.RFC3339),
	)
	return b.String()
}
