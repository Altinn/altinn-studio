package maskinporten

import (
	"context"
	"encoding/json"
	"errors"
	"testing"
	"time"

	. "github.com/onsi/gomega"
	apimeta "k8s.io/apimachinery/pkg/api/meta"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/operatorcontext"
)

const testRotationFingerprint = "rotation-fingerprint-1"

func TestHasAuthoritativeClientIdentity(t *testing.T) {
	g := NewWithT(t)

	g.Expect(hasAuthoritativeClientIdentity(nil, "")).To(BeFalse())
	g.Expect(hasAuthoritativeClientIdentity(nil, "   ")).To(BeFalse())
	g.Expect(hasAuthoritativeClientIdentity(&SecretStateContent{ClientId: ""}, "")).To(BeFalse())
	g.Expect(hasAuthoritativeClientIdentity(&SecretStateContent{ClientId: "mp-client"}, "")).To(BeTrue())
	g.Expect(hasAuthoritativeClientIdentity(nil, "status-client")).To(BeTrue())
}

func TestShouldRequireClientIdentityForDeletion(t *testing.T) {
	g := NewWithT(t)

	instance := &resourcesv1alpha1.MaskinportenClient{}
	g.Expect(shouldRequireClientIdentityForDeletion(instance)).To(BeFalse())

	instance.Status.Conditions = []metav1.Condition{
		{
			Type:   ConditionTypeClientRegistered,
			Status: metav1.ConditionTrue,
		},
	}
	g.Expect(shouldRequireClientIdentityForDeletion(instance)).To(BeTrue())

	instance.Status.Conditions = []metav1.Condition{
		{
			Type:   ConditionTypeClientRegistered,
			Status: metav1.ConditionFalse,
		},
	}
	g.Expect(shouldRequireClientIdentityForDeletion(instance)).To(BeFalse())
}

func TestMarkRotationRestartPending_TracksNewRotation(t *testing.T) {
	g := NewWithT(t)
	detectedAt := time.Date(2026, 6, 15, 1, 30, 0, 0, time.UTC)
	instance := &resourcesv1alpha1.MaskinportenClient{}

	markRotationRestartPending(instance, testRotationFingerprint, detectedAt)

	g.Expect(instance.Status.PendingSecretRotationFingerprint).To(Equal(testRotationFingerprint))
	g.Expect(instance.Status.PendingSecretRotationDetectedAt.Time).To(Equal(detectedAt))
	g.Expect(instance.Status.Conditions).To(ContainElement(WithTransform(
		func(condition metav1.Condition) string { return condition.Type + ":" + string(condition.Status) },
		Equal(ConditionTypeRotationRestart+":"+string(metav1.ConditionTrue)),
	)))
}

func TestMarkRotationRestartPending_IgnoresAlreadyRestartedRotation(t *testing.T) {
	g := NewWithT(t)
	instance := &resourcesv1alpha1.MaskinportenClient{
		Status: resourcesv1alpha1.MaskinportenClientStatus{
			LastSecretRotationRestartedFingerprint: testRotationFingerprint,
		},
	}

	markRotationRestartPending(instance, testRotationFingerprint, time.Now())

	g.Expect(instance.Status.PendingSecretRotationFingerprint).To(BeEmpty())
}

// The controller records ReconcileError's Type as the run span's error.type, which the operator dashboard
// queries.
func TestReconcileErrorTypes(t *testing.T) {
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	cases := []struct {
		name     string
		wantType string
		setup    []byte
		fault    fuzzFault
	}{
		{"reading state fails", "fetch_current_state", []byte{opReconcile, opPortalDeletesClient}, fuzzFault{}},
		{"a command fails", "reconcile", nil, fuzzFault{op: opReconcileFailing, kind: cmdCreateClientInApi}},
		{"the status write fails", "update_status", nil, fuzzFault{op: opReconcileFailing, kind: cmdStatusUpdate}},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			g := NewWithT(t)
			w := newFuzzWorld(t, opCtx)
			for _, op := range c.setup {
				w.step(op, 0)
			}
			w.fault = c.fault

			err := w.reconciler().Reconcile(w.context(), w.cfg, w.request())

			reconcileErr, ok := errors.AsType[*ReconcileError](err)
			g.Expect(ok).To(BeTrue(), "error %v", err)
			g.Expect(reconcileErr.Type).To(Equal(c.wantType))
		})
	}
}

// When a command fails, status still records what the commands before it did, such as the client a
// create made before the secret write failed.
func TestReconcileRecordsCommandsBeforeAFailure(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	w.fault = fuzzFault{op: opReconcileFailing, kind: cmdUpdateSecretContent}

	err := w.reconciler().Reconcile(w.context(), w.cfg, w.request())

	g.Expect(err).To(MatchError(errFuzzInjected))
	ids := w.clientIdsByName()
	g.Expect(ids).To(HaveLen(1))
	g.Expect(w.crd.Status.ClientId).To(Equal(ids[0]))
	g.Expect(isClientRegistered(w.crd)).To(BeTrue())
	g.Expect(apimeta.IsStatusConditionTrue(w.crd.Status.Conditions, ConditionTypeReady)).To(BeFalse())
}

func TestReconcileAfterAFailureDoesNotKeepEarlierCredentials(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	g.Expect(w.reconcile(opReconcile, 0)).To(Succeed())
	oldClientId := w.crd.Status.ClientId
	g.Expect(apimeta.IsStatusConditionTrue(w.crd.Status.Conditions, ConditionTypeSecretSynced)).To(BeTrue())
	g.Expect(w.crd.Status.KeyIds).NotTo(BeEmpty())
	g.Expect(w.crd.Status.ActiveKeyExpiresAt).NotTo(BeNil())

	// The client is deleted in the portal, and its settings removed from the secret, as the runbook says.
	// The recreated client's settings then fail to reach the secret.
	delete(w.api, oldClientId)
	DeleteSecretStateContent(w.secret)
	w.fault = fuzzFault{op: opReconcileFailing, kind: cmdUpdateSecretContent}
	err := w.reconciler().Reconcile(w.context(), w.cfg, w.request())

	g.Expect(err).To(MatchError(errFuzzInjected))
	g.Expect(w.crd.Status.ClientId).NotTo(Equal(oldClientId))
	g.Expect(isClientRegistered(w.crd)).To(BeTrue())
	g.Expect(apimeta.IsStatusConditionTrue(w.crd.Status.Conditions, ConditionTypeSecretSynced)).To(BeFalse())
	g.Expect(w.crd.Status.KeyIds).To(BeEmpty())
	g.Expect(w.crd.Status.ActiveKeyExpiresAt).To(BeNil())
	g.Expect(apimeta.IsStatusConditionTrue(w.crd.Status.Conditions, ConditionTypeReady)).To(BeFalse())
}

func TestReconcileKeepsTheIdOfAClientFoundByName(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	g.Expect(w.reconcile(opReconcile, 0)).To(Succeed())
	clientId := w.crd.Status.ClientId

	// The app comes back without its settings or status, as in a new cluster, and the key upload to the
	// client found by name fails. Then the client is deleted in the portal, and the app is deleted.
	DeleteSecretStateContent(w.secret)
	w.crd.Status = resourcesv1alpha1.MaskinportenClientStatus{}
	w.fault = fuzzFault{op: opReconcileFailing, kind: cmdUpdateClientInApi}
	g.Expect(w.reconciler().Reconcile(w.context(), w.cfg, w.request())).To(MatchError(errFuzzInjected))
	w.fault = fuzzFault{}
	g.Expect(w.crd.Status.ClientId).To(Equal(clientId))
	g.Expect(isClientRegistered(w.crd)).To(BeTrue())

	delete(w.api, clientId)
	w.step(opDeleteCrd, 0)
	g.Expect(w.reconcile(opReconcile, 0)).To(Succeed())
	g.Expect(w.crd).To(BeNil())
}

func TestReconcileRecordsAClientDeletedInThePortal(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	g.Expect(w.reconcile(opReconcile, 0)).To(Succeed())

	clientId := w.crd.Status.ClientId
	delete(w.api, clientId)
	err := w.reconciler().Reconcile(w.context(), w.cfg, w.request())

	g.Expect(err).To(MatchError(ErrClientNotFound))
	registered := apimeta.FindStatusCondition(w.crd.Status.Conditions, ConditionTypeClientRegistered)
	g.Expect(registered).NotTo(BeNil())
	g.Expect(registered.Status).To(Equal(metav1.ConditionFalse))
	g.Expect(registered.Reason).To(Equal("NotFound"))
	g.Expect(w.crd.Status.ClientId).To(Equal(clientId))
	g.Expect(apimeta.IsStatusConditionFalse(w.crd.Status.Conditions, ConditionTypeReady)).To(BeTrue())
}

func TestReconcileNamesTheClientItFound(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	g.Expect(w.reconcile(opReconcile, 0)).To(Succeed())
	g.Expect(isClientRegistered(w.crd)).To(BeTrue())

	// The client and its settings are gone, another client has the app's name, and the key upload to it fails.
	delete(w.api, w.crd.Status.ClientId)
	DeleteSecretStateContent(w.secret)
	name := w.clientName()
	other := w.addApiClient(&AddClientRequest{ClientName: &name}, &crypto.Jwks{Keys: []*crypto.Jwk{}})
	w.fault = fuzzFault{op: opReconcileFailing, kind: cmdUpdateClientInApi}
	g.Expect(w.reconciler().Reconcile(w.context(), w.cfg, w.request())).To(MatchError(errFuzzInjected))

	g.Expect(w.crd.Status.ClientId).To(Equal(other))
	registered := apimeta.FindStatusCondition(w.crd.Status.Conditions, ConditionTypeClientRegistered)
	g.Expect(registered).NotTo(BeNil())
	g.Expect(registered.Message).To(ContainSubstring(other))
}

func TestReconcileDoesNotDenyAClientACreateMadeBeforeFailing(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	w.fault = fuzzFault{op: opReconcilePartial, kind: cmdCreateClientInApi}

	err := w.reconciler().Reconcile(w.context(), w.cfg, w.request())

	g.Expect(err).To(MatchError(errFuzzInjected))
	g.Expect(w.clientIdsByName()).To(HaveLen(1)) // created, but its keys weren't uploaded
	registered := apimeta.FindStatusCondition(w.crd.Status.Conditions, ConditionTypeClientRegistered)
	g.Expect(registered == nil || registered.Status != metav1.ConditionFalse).To(BeTrue())
}

func TestReconcileWritesStatusForSettingsWithANullKey(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	g.Expect(w.reconcile(opReconcile, 0)).To(Succeed())
	var settings map[string]map[string]any
	g.Expect(json.Unmarshal(w.secret.Data[JsonFileName], &settings)).To(Succeed())
	jwks, ok := settings["MaskinportenSettings"]["Jwks"].(map[string]any)
	g.Expect(ok).To(BeTrue())
	keys, ok := jwks["keys"].([]any)
	g.Expect(ok).To(BeTrue())
	jwks["keys"] = append(keys, nil)
	keyId := w.crd.Status.KeyIds[0]
	data, err := json.Marshal(settings)
	g.Expect(err).NotTo(HaveOccurred())
	w.secret.Data[JsonFileName] = data

	g.Expect(w.reconciler().Reconcile(w.context(), w.cfg, w.request())).NotTo(Succeed())

	g.Expect(apimeta.IsStatusConditionFalse(w.crd.Status.Conditions, ConditionTypeReady)).To(BeTrue())
	g.Expect(w.crd.Status.KeyIds).To(Equal([]string{keyId}))
}

func TestReconcileDeletesTheOtherClientsForANameUsingOldest(t *testing.T) {
	g := NewWithT(t)
	opCtx := operatorcontext.DiscoverOrDie(context.Background(), operatorcontext.EnvironmentLocal, nil)
	w := newFuzzWorld(t, opCtx)
	g.Expect(w.reconcile(opReconcile, 0)).To(Succeed())
	clientId := w.crd.Status.ClientId
	clientNamesUsingOldest[w.clientName()] = true
	t.Cleanup(func() { delete(clientNamesUsingOldest, w.clientName()) })

	// Another client gets the app's name, and the app comes back without its settings or status,
	// as in a new cluster.
	name := w.clientName()
	w.addApiClient(&AddClientRequest{ClientName: &name}, &crypto.Jwks{Keys: []*crypto.Jwk{}})
	DeleteSecretStateContent(w.secret)
	w.crd.Status = resourcesv1alpha1.MaskinportenClientStatus{}

	// The key upload after the delete fails: the deleted client was a duplicate, not the app's.
	w.fault = fuzzFault{op: opReconcileFailing, kind: cmdUpdateClientInApi}
	g.Expect(w.reconciler().Reconcile(w.context(), w.cfg, w.request())).To(MatchError(errFuzzInjected))
	w.fault = fuzzFault{}
	g.Expect(w.clientIdsByName()).To(Equal([]string{clientId}))
	g.Expect(isClientRegistered(w.crd)).To(BeTrue())

	g.Expect(w.reconciler().Reconcile(w.context(), w.cfg, w.request())).To(Succeed())
	g.Expect(w.secretContent().ClientId).To(Equal(clientId))
	g.Expect(w.crd.Status.ClientId).To(Equal(clientId))
	g.Expect(isClientRegistered(w.crd)).To(BeTrue())
	g.Expect(apimeta.IsStatusConditionTrue(w.crd.Status.Conditions, ConditionTypeReady)).To(BeTrue())
}
