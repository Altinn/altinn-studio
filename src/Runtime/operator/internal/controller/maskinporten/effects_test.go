package maskinporten

import (
	"context"
	"errors"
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
	"altinn.studio/operator/internal/crypto"
	mpdomain "altinn.studio/operator/internal/maskinporten"
)

// The lifecycle tests in internal/maskinporten carry out commands against their own world. These tests
// cover how the controller carries out the commands, and the order of the API calls the world assumes.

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
	return effects{r: r}, kc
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

var errApiCallFailed = errors.New("API call failed")

// recordingApi records the self-service API calls effects makes, and fails the one named in failOn.
type recordingApi struct {
	failOn string
	calls  []string
}

func (a *recordingApi) call(name string) error {
	a.calls = append(a.calls, name)
	if name == a.failOn {
		return errApiCallFailed
	}
	return nil
}

func (a *recordingApi) GetAllClients(context.Context) ([]mpdomain.ClientResponse, error) {
	return nil, a.call("GetAllClients")
}

func (a *recordingApi) GetClient(context.Context, string) (*mpdomain.ClientResponse, *crypto.Jwks, error) {
	return nil, nil, a.call("GetClient")
}

func (a *recordingApi) CreateClient(
	context.Context,
	*mpdomain.AddClientRequest,
	*crypto.Jwks,
) (*mpdomain.ClientResponse, error) {
	if err := a.call("CreateClient"); err != nil {
		return nil, err
	}
	return &mpdomain.ClientResponse{ClientId: "client-1"}, nil
}

func (a *recordingApi) UpdateClient(
	context.Context,
	string,
	*mpdomain.UpdateClientRequest,
) (*mpdomain.ClientResponse, error) {
	return nil, a.call("UpdateClient")
}

func (a *recordingApi) CreateClientJwks(context.Context, string, *crypto.Jwks) error {
	return a.call("CreateClientJwks")
}

func (a *recordingApi) DeleteClient(context.Context, string) error {
	return a.call("DeleteClient")
}

func TestEffectsApplyApiCommands(t *testing.T) {
	ctx := context.Background()
	req := &mpdomain.AddClientRequest{Scopes: []string{"altinn:test/scope.read"}}
	jwks := &crypto.Jwks{}
	update := func(req *mpdomain.AddClientRequest, jwks *crypto.Jwks) mpdomain.Command {
		return mpdomain.NewUpdateClientInApiCommand(&mpdomain.ApiState{ClientId: "client-1", Req: req, Jwks: jwks})
	}

	cases := []struct {
		name      string
		cmd       mpdomain.Command
		failOn    string
		wantCalls []string
	}{
		{"update scopes and keys", update(req, jwks), "", []string{"UpdateClient", "CreateClientJwks"}},
		{"scope update fails", update(req, jwks), "UpdateClient", []string{"UpdateClient"}},
		{
			"key upload fails after scopes", update(req, jwks), "CreateClientJwks",
			[]string{"UpdateClient", "CreateClientJwks"},
		},
		{"update scopes only", update(req, nil), "", []string{"UpdateClient"}},
		{"update keys only", update(nil, jwks), "", []string{"CreateClientJwks"}},
		{"delete", mpdomain.NewDeleteClientInApiCommand("client-1"), "", []string{"DeleteClient"}},
		{"create", mpdomain.NewCreateClientInApiCommand(
			&mpdomain.ApiState{Req: req, Jwks: jwks},
			func(any) error { return nil },
		), "", []string{"CreateClient"}},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			g := NewWithT(t)
			api := &recordingApi{failOn: c.failOn}
			e, _ := newEffectsForTest(t)
			e.api = api

			resp, err := e.Apply(ctx, &mpdomain.ClientState{}, &c.cmd)

			g.Expect(api.calls).To(Equal(c.wantCalls))
			if c.failOn != "" {
				g.Expect(err).To(MatchError(errApiCallFailed))
				return
			}
			g.Expect(err).NotTo(HaveOccurred())
			if _, ok := c.cmd.Data.(*mpdomain.CreateClientInApiCommand); ok {
				g.Expect(resp).To(Equal(&mpdomain.CreateClientInApiCommandResponse{
					Resp: &mpdomain.ClientResponse{ClientId: "client-1"},
				}))
			}
		})
	}
}
