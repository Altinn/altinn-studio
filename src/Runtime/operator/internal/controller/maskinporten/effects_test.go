package maskinporten

import (
	"context"
	"testing"
	"time"

	. "github.com/onsi/gomega"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	k8sruntime "k8s.io/apimachinery/pkg/runtime"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/client/fake"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	opclock "altinn.studio/operator/internal/clock"
	mpdomain "altinn.studio/operator/internal/maskinporten"
)

// The lifecycle tests in internal/maskinporten carry out commands against their own world. These tests
// cover how the controller carries out the Kubernetes commands.

var effectsTestNow = time.Date(2026, 6, 15, 1, 30, 0, 0, time.UTC)

type effectsTestRuntime struct {
	rotationRolloutTestRuntime
}

func (effectsTestRuntime) GetClock() opclock.Clock {
	return opclock.NewFakeClockAt(effectsTestNow)
}

func newEffectsForTest(t *testing.T, objects ...client.Object) (effects, client.Client) {
	t.Helper()
	scheme := k8sruntime.NewScheme()
	g := NewWithT(t)
	g.Expect(corev1.AddToScheme(scheme)).To(Succeed())
	g.Expect(resourcesv1alpha1.AddToScheme(scheme)).To(Succeed())
	kc := fake.NewClientBuilder().
		WithScheme(scheme).
		WithObjects(objects...).
		WithStatusSubresource(&resourcesv1alpha1.MaskinportenClient{}).
		Build()
	r := &MaskinportenClientReconciler{
		Client:  kc,
		Scheme:  scheme,
		runtime: effectsTestRuntime{rotationRolloutTestRuntime{serviceOwnerID: "ttd"}},
	}
	return effects{r}, kc
}

func effectsTestSecret() *corev1.Secret {
	return &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{
			Name:      "ttd-testapp-deployment-secrets",
			Namespace: "default",
			Labels:    map[string]string{"app": "ttd-testapp-deployment"},
		},
		Type: corev1.SecretTypeOpaque,
	}
}

func effectsTestCrd() *resourcesv1alpha1.MaskinportenClient {
	return &resourcesv1alpha1.MaskinportenClient{
		ObjectMeta: metav1.ObjectMeta{
			Name:        "ttd-testapp",
			Namespace:   "default",
			Annotations: map[string]string{mpdomain.AnnotationRotateJwk: "true"},
		},
	}
}

func effectsTestState(
	t *testing.T,
	kc client.Client,
	secret *corev1.Secret,
) *mpdomain.ClientState {
	t.Helper()
	crd := &resourcesv1alpha1.MaskinportenClient{}
	NewWithT(t).Expect(kc.Get(context.Background(), client.ObjectKey{
		Namespace: "default",
		Name:      "ttd-testapp",
	}, crd)).To(Succeed())
	return &mpdomain.ClientState{Crd: crd, Secret: mpdomain.SecretState{Manifest: secret}}
}

func TestEffectsGetAppSecret(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()

	e, _ := newEffectsForTest(t, effectsTestSecret())
	secret, err := e.GetAppSecret(ctx, "default", "testapp")
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(secret).NotTo(BeNil())
	g.Expect(secret.Name).To(Equal("ttd-testapp-deployment-secrets"))

	secret, err = e.GetAppSecret(ctx, "default", "otherapp")
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(secret).To(BeNil())

	second := effectsTestSecret()
	second.Name = "second"
	e, _ = newEffectsForTest(t, effectsTestSecret(), second)
	_, err = e.GetAppSecret(ctx, "default", "testapp")
	g.Expect(err).To(MatchError(errUnexpectedSecretCount))

	wrongType := effectsTestSecret()
	wrongType.Type = corev1.SecretTypeDockerConfigJson
	e, _ = newEffectsForTest(t, wrongType)
	_, err = e.GetAppSecret(ctx, "default", "testapp")
	g.Expect(err).To(MatchError(errUnexpectedSecretType))
}

func TestEffectsApplyUpdateSecretContent(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	content := &mpdomain.SecretStateContent{ClientId: "client-1", Authority: "https://test.maskinporten.no/"}

	for _, rotation := range []bool{false, true} {
		secret := effectsTestSecret()
		e, kc := newEffectsForTest(t, effectsTestCrd(), secret)
		cmd := mpdomain.NewUpdateSecretContentCommand(content)
		if rotation {
			cmd = mpdomain.NewUpdateSecretContentCommandForRotation(content)
		}

		_, err := e.Apply(ctx, effectsTestState(t, kc, secret), &cmd)
		g.Expect(err).NotTo(HaveOccurred())

		stored := &corev1.Secret{}
		g.Expect(kc.Get(ctx, client.ObjectKeyFromObject(secret), stored)).To(Succeed())
		storedContent, err := mpdomain.DeserializeSecretStateContent(stored)
		g.Expect(err).NotTo(HaveOccurred())
		g.Expect(storedContent.ClientId).To(Equal("client-1"))
		if rotation {
			g.Expect(stored.Annotations).To(HaveKeyWithValue(
				mpdomain.AnnotationSecretVersion,
				content.RotationFingerprint(),
			))
			g.Expect(stored.Annotations).To(HaveKeyWithValue(
				mpdomain.AnnotationSecretRotatedAt,
				effectsTestNow.Format(time.RFC3339),
			))
		} else {
			g.Expect(stored.Annotations).NotTo(HaveKey(mpdomain.AnnotationSecretVersion))
			g.Expect(stored.Annotations).NotTo(HaveKey(mpdomain.AnnotationSecretRotatedAt))
		}
	}
}

func TestEffectsApplyDeleteSecretContent(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	secret := effectsTestSecret()
	g.Expect((&mpdomain.SecretStateContent{ClientId: "client-1"}).SerializeTo(secret)).To(Succeed())
	e, kc := newEffectsForTest(t, effectsTestCrd(), secret)
	cmd := mpdomain.NewDeleteSecretContentCommand()

	_, err := e.Apply(ctx, effectsTestState(t, kc, secret), &cmd)
	g.Expect(err).NotTo(HaveOccurred())
	stored := &corev1.Secret{}
	g.Expect(kc.Get(ctx, client.ObjectKeyFromObject(secret), stored)).To(Succeed())
	g.Expect(stored.Data).NotTo(HaveKey(mpdomain.JsonFileName))

	// A secret that is already gone, for example pruned by Flux, is not an error.
	g.Expect(kc.Delete(ctx, stored)).To(Succeed())
	_, err = e.Apply(ctx, effectsTestState(t, kc, secret), &cmd)
	g.Expect(err).NotTo(HaveOccurred())
}

func TestEffectsApplyCrdCommands(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	e, kc := newEffectsForTest(t, effectsTestCrd())
	state := effectsTestState(t, kc, nil)
	stored := func() *resourcesv1alpha1.MaskinportenClient {
		crd := &resourcesv1alpha1.MaskinportenClient{}
		g.Expect(kc.Get(ctx, client.ObjectKeyFromObject(state.Crd), crd)).To(Succeed())
		return crd
	}

	addFinalizer := mpdomain.NewAddFinalizerCommand()
	_, err := e.Apply(ctx, state, &addFinalizer)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(stored().Finalizers).To(ContainElement(mpdomain.FinalizerName))
	g.Expect(state.Crd.ResourceVersion).To(Equal(stored().ResourceVersion))

	removeAnnotation := mpdomain.NewRemoveRotateAnnotationCommand()
	_, err = e.Apply(ctx, state, &removeAnnotation)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(stored().Annotations).NotTo(HaveKey(mpdomain.AnnotationRotateJwk))
	g.Expect(state.Crd.ResourceVersion).To(Equal(stored().ResourceVersion))

	// Removing the last finalizer of an object being deleted lets Kubernetes remove it.
	g.Expect(kc.Delete(ctx, stored())).To(Succeed())
	state = effectsTestState(t, kc, nil)
	removeFinalizer := mpdomain.NewRemoveFinalizerCommand()
	_, err = e.Apply(ctx, state, &removeFinalizer)
	g.Expect(err).NotTo(HaveOccurred())
	err = kc.Get(ctx, client.ObjectKeyFromObject(state.Crd), &resourcesv1alpha1.MaskinportenClient{})
	g.Expect(apierrors.IsNotFound(err)).To(BeTrue())
}
