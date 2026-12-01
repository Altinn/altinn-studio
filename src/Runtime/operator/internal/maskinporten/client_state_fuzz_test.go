//nolint:cyclop,gocyclo,nestif // The action, command and invariant switches read best flat; splitting them hides the model.
package maskinporten

import (
	"context"
	"errors"
	"fmt"
	"slices"
	"strings"
	"testing"
	"time"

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

// The lifecycle tests drive ClientState.Reconcile through sequences of reconciles, failing
// commands and changes made by other actors, against an in-memory world of the
// MaskinportenClient, the Maskinporten API, the app secret and the app pods. They check
// invariants after every step, and that the controller converges once the changes stop.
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
// The world mirrors how the controller observes state (fetchCurrentState) and executes
// commands (MaskinportenClientReconciler.reconcile and updateStatus). If those change,
// change the world too.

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
	{"create, then status write fails", []byte{opReconcileFailing, cmdStatusUpdate}},
	{"secret settings emptied", []byte{opReconcile, opClearSecretSettings, opReconcile}},
	{"secret settings emptied, then app deleted", []byte{opReconcile, opClearSecretSettings, opDeleteCrd}},
	{"app deleted while another finalizer holds the CRD", []byte{
		opAddForeignFinalizer, opReconcile, opDeleteCrd, opReconcile, opReconcile,
	}},
	{"secret settings lost while scopes change", []byte{opReconcile, opWipeSecretContent, opSetScopes, 1, opReconcile}},
	{"forced rotation requested before the client exists", []byte{opSetRotateAnnotation, opReconcile}},
	{"create fails between client and key upload", []byte{opReconcilePartial, cmdCreateClientInApi, opReconcile}},
	{"duplicate created, then app deleted without a known client", []byte{
		opReconcileFailing, cmdStatusUpdate, opPortalCreatesDuplicate, opWipeSecretContent, opDeleteCrd,
	}},
	{"scope change with rotation fails between scopes and keys", []byte{
		opReconcile, opPodsLoadSecret, opSetScopes, 1, opSetRotateAnnotation,
		opReconcilePartial, cmdUpdateClientInApi, opReconcile,
	}},
}

func TestClientStateLifecycleScenarios(t *testing.T) {
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	for _, s := range lifecycleScenarios {
		t.Run(s.name, func(t *testing.T) {
			runLifecycleScript(t, opCtx, s.script)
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

func runLifecycleScript(t *testing.T, opCtx *operatorcontext.Context, script []byte) {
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
}

const fuzzMaxScriptLen = 64

// Actions. They are byte constants so scenarios read as scripts.
const (
	opReconcile              byte = iota // the controller reconciles and every command succeeds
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
	opCount
)

func opTakesParam(op byte) bool {
	switch op {
	case opReconcileFailing, opReconcileAmbiguous, opReconcilePartial, opAdvanceClock, opSetScopes,
		opPortalReplacesJwks:
		return true
	}
	return false
}

// Command kinds, the parameter of opReconcileFailing and opReconcileAmbiguous. A failure hits the
// first command of the kind; only UpdateClientInApi can occur twice in a command list.
const (
	cmdAddFinalizer byte = iota
	cmdCreateClientInApi
	cmdUpdateClientInApi
	cmdUpdateSecretContent
	cmdDeleteClientInApi
	cmdDeleteSecretContent
	cmdRemoveRotateAnnotation
	cmdRemoveFinalizer
	cmdStatusUpdate // not a command: every command succeeds, then the status write fails
	failKindCount
)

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
}

const fuzzAltAuthority = "https://alt.test.maskinporten.no"

const fuzzForeignFinalizer = "example.com/other"

// fuzzKeySizeBits keeps key generation fast. Key material is irrelevant to the state machine.
const fuzzKeySizeBits = 1024

var (
	errFuzzClientNotFound            = errors.New("client in secret not found in Maskinporten API")
	errFuzzDeletionIdentityRequired  = errors.New("deletion requires client identity")
	errFuzzSecretNotFound            = errors.New("secret not found")
	errFuzzApiClientNotFoundOnUpdate = errors.New("client not found on update")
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
	case opReconcile, opReconcileFailing, opReconcileAmbiguous, opReconcilePartial:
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

// --- Observation: mirrors MaskinportenClientReconciler.fetchCurrentState ---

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
		jwks.Keys = slices.Clone(c.jwks.Keys)
	}
	return &ClientResponse{ClientId: id, ClientName: &name, Scopes: slices.Clone(c.scopes)}, jwks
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

func (w *fuzzWorld) observe() (*ClientState, error) {
	crd := w.crd.DeepCopy()
	deleting := crd.DeletionTimestamp != nil
	var secret *corev1.Secret
	if w.secret != nil {
		secret = w.secret.DeepCopy()
	}
	content := w.secretContent()
	statusClientId := strings.TrimSpace(crd.Status.ClientId)

	var client *ClientResponse
	var jwks *crypto.Jwks
	if content != nil && content.ClientId != "" {
		client, jwks = w.getClient(content.ClientId)
		if client == nil && !deleting {
			return nil, errFuzzClientNotFound
		}
	} else {
		if deleting && statusClientId != "" {
			client, jwks = w.getClient(statusClientId)
		}
		if client == nil {
			var err error
			if client, jwks, err = w.findClientByName(deleting); err != nil {
				return nil, err
			}
		}
	}

	if deleting && client == nil && isClientRegistered(crd) {
		hasIdentity := (content != nil && strings.TrimSpace(content.ClientId) != "") || statusClientId != ""
		if !hasIdentity {
			return nil, errFuzzDeletionIdentityRequired
		}
	}

	if content != nil && content.ClientId == "" && !deleting {
		content = nil // settings without a client ID are treated as missing
	}

	return NewClientState(crd, client, jwks, secret, content)
}

func (w *fuzzWorld) findClientByName(deleting bool) (*ClientResponse, *crypto.Jwks, error) {
	ids := w.clientIdsByName()
	clients := make([]ClientResponse, 0, len(ids))
	for _, id := range ids {
		c, _ := w.getClient(id)
		clients = append(clients, *c)
	}
	match, err := FindClientByName(clients, w.clientName(), strings.TrimSpace(w.crd.Status.ClientId))
	if err != nil && (!deleting || !errors.Is(err, ErrDuplicateClientName)) {
		return nil, nil, err
	}
	if match == nil {
		return nil, nil, nil
	}
	client, jwks := w.getClient(match.ClientId)
	return client, jwks, nil
}

// --- Command execution: mirrors MaskinportenClientReconciler.reconcile and updateStatus ---

// reconcile runs one controller reconcile. With opReconcileFailing or opReconcileAmbiguous,
// the command of kind failKind fails, if the reconcile emits one. It returns the observation error, if any.
func (w *fuzzWorld) reconcile(op byte, failKind byte) error {
	if w.crd == nil {
		return nil // instance not found: nothing to do
	}
	state, err := w.observe()
	if err != nil {
		if _, ok := errors.AsType[*MissingSecretError](err); ok {
			w.logf("reconcile: secret missing, requeue")
			return nil
		}
		w.logf("reconcile: observe error: %v", err)
		return err
	}

	commands, err := state.Reconcile(w.opCtx, w.cfg, w.crypto, w.clock)
	if err != nil {
		w.failf("Reconcile returned error: %v", err)
	}

	failIdx := -1
	statusWriteFails := false
	if op != opReconcile {
		failKind %= failKindCount
		statusWriteFails = failKind == cmdStatusUpdate
		failIdx = slices.IndexFunc(commands, func(c Command) bool { return commandKind(&c) == failKind })
	}
	w.logf("reconcile %v (fail at %d, ambiguous=%v, status write fails=%v)",
		commands.Strings(), failIdx, op == opReconcileAmbiguous, statusWriteFails)

	var effects []fuzzStatusEffect
	finalizerRemoved := false
	for i := range commands {
		cmd := &commands[i]
		if i == failIdx {
			if op == opReconcilePartial {
				w.applyFirstCall(cmd)
			}
			if op == opReconcileAmbiguous {
				if _, err := w.apply(cmd, false); err != nil {
					w.logf("  command %d error: %v", i, err)
				}
			}
			w.logf("  command %d failed", i)
			return nil // the controller records the error, but no status fields we model change
		}
		eff, err := w.apply(cmd, true)
		if err != nil {
			w.logf("  command %d error: %v", i, err)
			return nil
		}
		effects = append(effects, eff)
		if _, ok := cmd.Data.(*RemoveFinalizerCommand); ok {
			finalizerRemoved = true
		}
	}

	if finalizerRemoved || w.crd == nil || statusWriteFails {
		return nil
	}
	defer w.checkNothingLeft()
	if w.crd.DeletionTimestamp == nil && state.Secret.Content != nil && state.Secret.Content.ClientId != "" {
		w.crd.Status.ClientId = state.Secret.Content.ClientId // syncCredentialStatus
	}
	for _, e := range effects {
		if e.clientId != "" {
			w.crd.Status.ClientId = e.clientId
		}
		if e.registered != nil {
			status := metav1.ConditionFalse
			if *e.registered {
				status = metav1.ConditionTrue
			}
			apimeta.SetStatusCondition(&w.crd.Status.Conditions, metav1.Condition{
				Type:   ConditionTypeClientRegistered,
				Status: status,
				Reason: "Fuzz",
			})
		}
	}
	return nil
}

// applyFirstCall applies the first of the two API calls a command makes. CreateClient posts the
// client and then uploads its keys; UpdateClientInApi puts the scopes and then uploads keys.
func (w *fuzzWorld) applyFirstCall(cmd *Command) {
	switch data := cmd.Data.(type) {
	case *CreateClientInApiCommand:
		w.nextId++
		id := fmt.Sprintf("client-%d", w.nextId)
		w.api[id] = &fuzzApiClient{
			name:   *data.Api.Req.ClientName,
			scopes: slices.Clone(data.Api.Req.Scopes),
			jwks:   &crypto.Jwks{Keys: []*crypto.Jwk{}},
		}
		w.logf("  created %s without keys", id)
	case *UpdateClientInApiCommand:
		if c, ok := w.api[data.Api.ClientId]; ok && data.Api.Req != nil && data.Api.Jwks != nil {
			c.scopes = slices.Clone(data.Api.Req.Scopes)
			w.logf("  updated scopes of %s, not its keys", data.Api.ClientId)
		}
	}
}

// checkNothingLeft checks that a reconcile where every command succeeded left nothing to do.
// Otherwise the remaining work waits for the next periodic reconcile, a day later.
func (w *fuzzWorld) checkNothingLeft() {
	w.t.Helper()
	if w.crd == nil {
		return
	}
	state, err := w.observe()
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

// fuzzStatusEffect is what a successful command contributes to the CRD status (see updateStatus).
type fuzzStatusEffect struct {
	registered *bool
	clientId   string
}

// apply executes one command against the world. With respond=false the remote effect lands
// but the controller never sees the response (callbacks are not run).
func (w *fuzzWorld) apply(cmd *Command, respond bool) (fuzzStatusEffect, error) {
	type eff = fuzzStatusEffect
	yes, no := true, false

	switch data := cmd.Data.(type) {
	case *AddFinalizerCommand:
		if !controllerutil.AddFinalizer(w.crd, FinalizerName) {
			w.failf("AddFinalizerCommand while the finalizer is present: the controller exits on this assertion")
		}
		return eff{}, nil

	case *CreateClientInApiCommand:
		w.nextId++
		id := fmt.Sprintf("client-%d", w.nextId)
		name := ""
		if data.Api.Req != nil && data.Api.Req.ClientName != nil {
			name = *data.Api.Req.ClientName
		}
		var scopes []string
		if data.Api.Req != nil {
			scopes = slices.Clone(data.Api.Req.Scopes)
		}
		w.api[id] = &fuzzApiClient{name: name, scopes: scopes, jwks: data.Api.Jwks}
		if !respond {
			return eff{}, nil
		}
		if err := cmd.Callback(&CreateClientInApiCommandResponse{Resp: &ClientResponse{ClientId: id}}); err != nil {
			return eff{}, err
		}
		return eff{clientId: data.Api.ClientId, registered: &yes}, nil

	case *UpdateClientInApiCommand:
		c, ok := w.api[data.Api.ClientId]
		if !ok {
			return eff{}, errFuzzApiClientNotFoundOnUpdate
		}
		if data.Api.Req != nil {
			c.scopes = slices.Clone(data.Api.Req.Scopes)
		}
		if data.Api.Jwks != nil {
			for _, k := range data.Api.Jwks.Keys {
				if !k.IsPublic() {
					w.failf("private key %s uploaded to Maskinporten API", k.KeyID())
				}
			}
			c.jwks = data.Api.Jwks
		}
		return eff{clientId: data.Api.ClientId, registered: &yes}, nil

	case *UpdateSecretContentCommand:
		if data.SecretContent.ClientId == "" {
			w.failf("UpdateSecretContentCommand without client ID")
		}
		if w.secret == nil {
			return eff{}, errFuzzSecretNotFound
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
		return eff{clientId: data.SecretContent.ClientId}, nil

	case *DeleteClientInApiCommand:
		if _, ok := w.api[data.ClientId]; !ok {
			return eff{}, errFuzzClientNotFound
		}
		delete(w.api, data.ClientId)
		return eff{registered: &no}, nil

	case *DeleteSecretContentCommand:
		if w.secret != nil { // not-found is ignored by the controller
			DeleteSecretStateContent(w.secret)
		}
		return eff{}, nil

	case *RemoveRotateAnnotationCommand:
		delete(w.crd.Annotations, AnnotationRotateJwk)
		return eff{}, nil

	case *RemoveFinalizerCommand:
		if !controllerutil.RemoveFinalizer(w.crd, FinalizerName) {
			w.failf("RemoveFinalizerCommand while the finalizer is absent: the controller exits on this assertion")
		}
		if w.crd.DeletionTimestamp != nil && len(w.crd.Finalizers) == 0 {
			w.crd = nil
		}
		return eff{}, nil

	default:
		w.failf("unhandled command %T", cmd.Data)
		return eff{}, nil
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
func (w *fuzzWorld) keyAccepted(content *SecretStateContent, keyId string) bool {
	if content == nil || content.ClientId == "" {
		return false
	}
	c, ok := w.api[content.ClientId]
	if !ok {
		return false
	}
	return slices.Contains(fuzzKeyIds(c.jwks), keyId)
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
		state, err := w.observe()
		if errors.Is(err, ErrDuplicateClientName) && w.crd.DeletionTimestamp == nil && i < maxReconciles {
			// Someone created a duplicate and the operator can't tell which client is the app's.
			// Apply the manual fix: remove the extra clients. Deletion must not need it.
			for _, id := range w.clientIdsByName()[1:] {
				delete(w.api, id)
			}
			w.logf("manual fix: remove duplicate clients")
			continue
		}
		if errors.Is(err, errFuzzClientNotFound) && i < maxReconciles {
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
	case !slices.Equal(fuzzKeyIds(w.api[ids[0]].jwks), fuzzKeyIds(content.Jwks)):
		w.failf("API keys %v, secret keys %v", fuzzKeyIds(w.api[ids[0]].jwks), fuzzKeyIds(content.Jwks))
	case content.Jwk == nil || !w.keyAccepted(content, content.Jwk.KeyID()):
		w.failf("secret's active key is not accepted by Maskinporten")
	case w.crd.Annotations[AnnotationRotateJwk] == "true":
		w.failf("rotate annotation still present in steady state")
	case content.Jwk != nil && !w.keyFresh(content.Jwk):
		w.failf("secret's active key %s is due for rotation in steady state", content.Jwk.KeyID())
	case w.crd.Status.ClientId != content.ClientId:
		w.failf("status has client %q, secret has %q", w.crd.Status.ClientId, content.ClientId)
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
