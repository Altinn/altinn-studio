package maskinporten

import (
	"testing"
	"time"

	. "github.com/onsi/gomega"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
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
