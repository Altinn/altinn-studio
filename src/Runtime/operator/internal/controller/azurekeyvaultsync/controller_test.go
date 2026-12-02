package azurekeyvaultsync

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"testing"
	"time"

	"github.com/go-logr/zapr"
	. "github.com/onsi/gomega"
	"go.uber.org/zap"
	"go.uber.org/zap/zaptest/observer"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	k8sruntime "k8s.io/apimachinery/pkg/runtime"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/client/fake"
	"sigs.k8s.io/controller-runtime/pkg/log"

	"altinn.studio/operator/internal"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/fakes"
	"altinn.studio/operator/internal/operatorcontext"
	rt "altinn.studio/operator/internal/runtime"
)

func newFakeK8sClient(initObjs ...client.Object) client.Client {
	scheme := k8sruntime.NewScheme()
	if err := corev1.AddToScheme(scheme); err != nil {
		panic(err)
	}
	return fake.NewClientBuilder().
		WithScheme(scheme).
		WithObjects(initObjs...).
		Build()
}

func (m KeyVaultSecretMapping) objectKey() client.ObjectKey {
	return client.ObjectKey{Name: m.Name, Namespace: m.Namespace}
}

func (m KeyVaultSecretMapping) fileData(secret *corev1.Secret) []byte {
	return secret.Data[m.FileName]
}

type testHarness struct {
	reconciler *AzureKeyVaultReconciler
	kvClient   *fakes.FakeKeyVaultClient
	k8sClient  client.Client
	clock      *opclock.FakeClock
}

func newTestRuntime(t *testing.T, clock *opclock.FakeClock, environment string) rt.Runtime {
	t.Helper()

	runtime, err := internal.NewRuntime(
		context.Background(),
		internal.WithClock(clock),
		internal.WithOperatorContext(&operatorcontext.Context{
			Environment: environment,
		}),
	)
	if err != nil {
		t.Fatalf("failed to create runtime: %v", err)
	}

	return runtime
}

func newTestHarness(t *testing.T, mappings []KeyVaultSecretMapping, initObjs ...client.Object) *testHarness {
	t.Helper()

	kvClient := fakes.NewFakeKeyVaultClient()
	k8sClient := newFakeK8sClient(initObjs...)
	clock := opclock.NewFakeClock()

	reconciler := NewReconcilerForTesting(
		newTestRuntime(t, clock, operatorcontext.EnvironmentLocal),
		k8sClient,
		kvClient,
		mappings,
	)

	return &testHarness{
		reconciler: reconciler,
		kvClient:   kvClient,
		k8sClient:  k8sClient,
		clock:      clock,
	}
}

func (*testHarness) ctx() context.Context {
	return context.Background()
}

func TestReconciler_CreatesSecretOnSync(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"secret-1", "secret-2"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping})

	h.kvClient.SetSecret(mapping.Secrets[0], "value-1")
	h.kvClient.SetSecret(mapping.Secrets[1], "value-2")

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).NotTo(HaveOccurred())

	var parsed map[string]string
	err = json.Unmarshal(mapping.fileData(secret), &parsed)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(parsed[mapping.Secrets[0]]).To(Equal("value-1"))
	g.Expect(parsed[mapping.Secrets[1]]).To(Equal("value-2"))

	g.Expect(secret.Labels["app.kubernetes.io/managed-by"]).To(Equal("altinn-studio-operator"))
}

func TestReconciler_UpdatesExistingSecret(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"secret-1"},
	}

	existingSecret := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{
			Name:      mapping.Name,
			Namespace: mapping.Namespace,
		},
		Data: map[string][]byte{
			mapping.FileName: []byte(`{"secret-1":"old-value"}`),
		},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping}, existingSecret)

	h.kvClient.SetSecret(mapping.Secrets[0], "new-value")

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).NotTo(HaveOccurred())

	var parsed map[string]string
	err = json.Unmarshal(mapping.fileData(secret), &parsed)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(parsed[mapping.Secrets[0]]).To(Equal("new-value"))
}

func TestReconciler_HandlesKVSecretNotFound(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"missing-secret"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping})

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).To(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).To(HaveOccurred())
}

func TestReconciler_HandlesTransientKVFailure(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"flaky-secret"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping})

	h.kvClient.SetError(mapping.Secrets[0], fakes.TransientError())

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).To(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).To(HaveOccurred())
}

func TestReconciler_ContinuesOnPartialFailure(t *testing.T) {
	g := NewWithT(t)

	goodMapping := KeyVaultSecretMapping{
		Name:      "good-k8s-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"good-secret"},
	}
	badMapping := KeyVaultSecretMapping{
		Name:      "bad-k8s-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"bad-secret"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{goodMapping, badMapping})

	h.kvClient.SetSecret(goodMapping.Secrets[0], "good-value")
	// bad-secret will return 404

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).To(HaveOccurred())

	// Good secret should be created
	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), goodMapping.objectKey(), secret)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(goodMapping.fileData(secret)).NotTo(BeEmpty())

	// Bad secret should not exist
	err = h.k8sClient.Get(h.ctx(), badMapping.objectKey(), secret)
	g.Expect(err).To(HaveOccurred())
}

// cancelingKeyVaultClient stands in for a Key Vault request that the operator's shutdown cancels.
type cancelingKeyVaultClient struct {
	cancel    context.CancelFunc
	failure   error
	requested []string
}

func (c *cancelingKeyVaultClient) GetSecret(_ context.Context, name, _ string) (string, error) {
	c.requested = append(c.requested, name)
	if c.failure != nil && len(c.requested) == 1 {
		return "", c.failure
	}
	c.cancel()
	return "", context.Canceled
}

func TestReconciler_StopsSyncingWhenCanceled(t *testing.T) {
	for _, priorFailure := range []error{nil, errRawMappingOutputMustBeString} {
		t.Run(fmt.Sprint(priorFailure), func(t *testing.T) {
			g := NewWithT(t)
			mappings := []KeyVaultSecretMapping{
				{Name: "first", Namespace: "default", FileName: "key", Secrets: []string{"first-secret"}},
				{Name: "second", Namespace: "default", FileName: "key", Secrets: []string{"second-secret"}},
				{Name: "third", Namespace: "default", FileName: "key", Secrets: []string{"third-secret"}},
			}
			core, logs := observer.New(zap.InfoLevel)
			logger := zapr.NewLogger(zap.New(core))
			ctx, cancel := context.WithCancel(log.IntoContext(context.Background(), logger))
			defer cancel()
			kvClient := &cancelingKeyVaultClient{cancel: cancel, failure: priorFailure}
			reconciler := NewReconcilerForTesting(
				newTestRuntime(t, opclock.NewFakeClock(), operatorcontext.EnvironmentLocal),
				newFakeK8sClient(),
				kvClient,
				mappings,
			)
			reconciler.logger = logger

			err := reconciler.SyncAll(ctx)
			g.Expect(errors.Is(err, context.Canceled)).To(BeTrue())
			wantRequested := []string{"first-secret"}
			wantErrors := 0
			if priorFailure != nil {
				g.Expect(errors.Is(err, priorFailure)).To(BeTrue())
				wantRequested = append(wantRequested, "second-secret")
				wantErrors = 1 // The mapping failure. The run itself was canceled.
			}
			g.Expect(kvClient.requested).To(Equal(wantRequested))
			g.Expect(logs.FilterLevelExact(zap.ErrorLevel).Len()).To(Equal(wantErrors))
			g.Expect(err.Error()).To(ContainSubstring(`get Key Vault secret "first-secret"`))
		})
	}
}

// keyVaultClientFunc is a Key Vault client that answers with a function.
type keyVaultClientFunc func(name string) (string, error)

func (f keyVaultClientFunc) GetSecret(_ context.Context, name, _ string) (string, error) {
	return f(name)
}

func TestReconciler_LogsAFailureThatCoincidesWithCancellation(t *testing.T) {
	g := NewWithT(t)
	mappings := []KeyVaultSecretMapping{
		{Name: "first", Namespace: "default", FileName: "key", Secrets: []string{"first-secret"}},
		{Name: "second", Namespace: "default", FileName: "key", Secrets: []string{"second-secret"}},
	}
	core, logs := observer.New(zap.InfoLevel)
	logger := zapr.NewLogger(zap.New(core))
	ctx, cancel := context.WithCancel(log.IntoContext(context.Background(), logger))
	defer cancel()
	var requested []string
	reconciler := NewReconcilerForTesting(
		newTestRuntime(t, opclock.NewFakeClock(), operatorcontext.EnvironmentLocal),
		newFakeK8sClient(),
		keyVaultClientFunc(func(name string) (string, error) {
			requested = append(requested, name)
			cancel()
			return "", fakes.TransientError()
		}),
		mappings,
	)
	reconciler.logger = logger

	err := reconciler.SyncAll(ctx)
	g.Expect(err).To(HaveOccurred())
	g.Expect(requested).To(Equal([]string{"first-secret"}))
	g.Expect(logs.FilterLevelExact(zap.ErrorLevel).Len()).To(Equal(1))
}

func TestReconciler_SyncsMultipleMappings(t *testing.T) {
	g := NewWithT(t)

	mapping1 := KeyVaultSecretMapping{
		Name:      "first",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"secret-a", "secret-b"},
	}
	mapping2 := KeyVaultSecretMapping{
		Name:      "second",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"secret-c"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping1, mapping2})

	h.kvClient.SetSecret(mapping1.Secrets[0], "a")
	h.kvClient.SetSecret(mapping1.Secrets[1], "b")
	h.kvClient.SetSecret(mapping2.Secrets[0], "c")

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())

	// Verify first secret
	secret1 := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping1.objectKey(), secret1)
	g.Expect(err).NotTo(HaveOccurred())

	var parsed1 map[string]string
	err = json.Unmarshal(mapping1.fileData(secret1), &parsed1)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(parsed1[mapping1.Secrets[0]]).To(Equal("a"))
	g.Expect(parsed1[mapping1.Secrets[1]]).To(Equal("b"))

	// Verify second secret
	secret2 := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping2.objectKey(), secret2)
	g.Expect(err).NotTo(HaveOccurred())

	var parsed2 map[string]string
	err = json.Unmarshal(mapping2.fileData(secret2), &parsed2)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(parsed2[mapping2.Secrets[0]]).To(Equal("c"))
}

func TestReconciler_PreservesOtherKeysInSecret(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"new-secret"},
	}

	existingSecret := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{
			Name:      mapping.Name,
			Namespace: mapping.Namespace,
		},
		Data: map[string][]byte{
			"other-file.txt": []byte("should-be-preserved"),
		},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping}, existingSecret)

	h.kvClient.SetSecret(mapping.Secrets[0], "new-value")

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).NotTo(HaveOccurred())

	g.Expect(mapping.fileData(secret)).NotTo(BeEmpty())
	g.Expect(string(secret.Data["other-file.txt"])).To(Equal("should-be-preserved"))
}

func TestReconciler_HandlesNilSecretData(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"secret-1"},
	}

	existingSecret := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{
			Name:      mapping.Name,
			Namespace: mapping.Namespace,
		},
		Data: nil,
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping}, existingSecret)

	h.kvClient.SetSecret(mapping.Secrets[0], "value-1")

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(mapping.fileData(secret)).NotTo(BeEmpty())
}

func TestReconciler_FailsIfAnySecretMissing(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"secret-1", "secret-2", "secret-3"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping})

	h.kvClient.SetSecret(mapping.Secrets[0], "value-1")
	// secret-2 missing
	h.kvClient.SetSecret(mapping.Secrets[2], "value-3")

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).To(HaveOccurred())

	// K8s secret should not be created when any KV secret is missing
	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).To(HaveOccurred())
}

func TestReconciler_NeedLeaderElection(t *testing.T) {
	g := NewWithT(t)

	h := newTestHarness(t, nil)

	g.Expect(h.reconciler.NeedLeaderElection()).To(BeTrue())
}

func TestReconciler_EmptyMappings(t *testing.T) {
	g := NewWithT(t)

	h := newTestHarness(t, []KeyVaultSecretMapping{})

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())
}

func TestReconciler_RecoversFromTransientError(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test-secret",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"flaky-secret"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping})

	// First sync fails
	h.kvClient.SetError(mapping.Secrets[0], fakes.TransientError())

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).To(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).To(HaveOccurred())

	// Second sync succeeds
	h.kvClient.ClearError(mapping.Secrets[0])
	h.kvClient.SetSecret(mapping.Secrets[0], "recovered-value")

	err = h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())

	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).NotTo(HaveOccurred())

	var parsed map[string]string
	err = json.Unmarshal(mapping.fileData(secret), &parsed)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(parsed[mapping.Secrets[0]]).To(Equal("recovered-value"))
}

func TestReconciler_RawOutputStoresPlainString(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "raw-secret",
		Namespace: "default",
		FileName:  "connection-string",
		Secrets:   []string{"ConnectionString"},
		Raw:       true,
		BuildOutput: func(secrets map[string]string) any {
			return secrets["ConnectionString"]
		},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping})
	h.kvClient.SetSecret("ConnectionString", "InstrumentationKey=abc123")

	err := h.reconciler.SyncAll(h.ctx())
	g.Expect(err).NotTo(HaveOccurred())

	secret := &corev1.Secret{}
	err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
	g.Expect(err).NotTo(HaveOccurred())

	// Raw output should NOT be JSON-encoded (no quotes)
	g.Expect(string(mapping.fileData(secret))).To(Equal("InstrumentationKey=abc123"))
}

func defaultMapping(t *testing.T, name string) KeyVaultSecretMapping {
	t.Helper()

	runtime := newTestRuntime(t, opclock.NewFakeClock(), operatorcontext.EnvironmentProd)
	for _, mapping := range DefaultMappings(runtime) {
		if mapping.Name == name {
			return mapping
		}
	}

	t.Fatalf("no default mapping named %q", name)
	return KeyVaultSecretMapping{}
}

// The files these mappings write are sent as credentials, the ingest token by the gateway as a
// bearer token and the pdf3 key by the relay, so any JSON encoding would be sent along with them.
func TestDefaultMappings_CredentialsAreDeliveredVerbatim(t *testing.T) {
	for _, tc := range []struct {
		name      string
		namespace string
		fileName  string
		kvSecret  string
	}{
		{"observability-ingest-token", "runtime-obs", "token", "Observability--Ingest--Token"},
		{"pdf3-upstream-api-key", "runtime-pdf3", "key", "Pdf3--Upstream--ApiKey"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			g := NewWithT(t)

			mapping := defaultMapping(t, tc.name)
			g.Expect(mapping.Namespace).To(Equal(tc.namespace))
			g.Expect(mapping.FileName).To(Equal(tc.fileName))
			g.Expect(mapping.Secrets).To(Equal([]string{tc.kvSecret}))

			h := newTestHarness(t, []KeyVaultSecretMapping{mapping})
			h.kvClient.SetSecret(mapping.Secrets[0], "gkQ2nT8pLxR4wZ6vB1sJ")

			err := h.reconciler.SyncAll(h.ctx())
			g.Expect(err).NotTo(HaveOccurred())

			secret := &corev1.Secret{}
			err = h.k8sClient.Get(h.ctx(), mapping.objectKey(), secret)
			g.Expect(err).NotTo(HaveOccurred())
			g.Expect(string(mapping.fileData(secret))).To(Equal("gkQ2nT8pLxR4wZ6vB1sJ"))
		})
	}
}

func retiredSecret(labels map[string]string) *corev1.Secret {
	return &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{
			Name:      "data-plane-azure-monitor-secret",
			Namespace: "runtime-obs",
			Labels:    labels,
		},
		Data: map[string][]byte{"connection-string": []byte("InstrumentationKey=abc123")},
	}
}

func TestReconciler_DeletesRetiredSecretItMade(t *testing.T) {
	g := NewWithT(t)

	secret := retiredSecret(map[string]string{"app.kubernetes.io/managed-by": "altinn-studio-operator"})
	h := newTestHarness(t, nil, secret)

	g.Expect(h.reconciler.SyncAll(h.ctx())).To(Succeed())
	err := h.k8sClient.Get(h.ctx(), client.ObjectKeyFromObject(secret), &corev1.Secret{})
	g.Expect(apierrors.IsNotFound(err)).To(BeTrue(), "got %v", err)

	g.Expect(h.reconciler.SyncAll(h.ctx())).To(Succeed())
}

func TestReconciler_KeepsRetiredSecretItDidNotMake(t *testing.T) {
	g := NewWithT(t)

	secret := retiredSecret(nil)
	h := newTestHarness(t, nil, secret)

	g.Expect(h.reconciler.SyncAll(h.ctx())).To(Succeed())
	g.Expect(h.k8sClient.Get(h.ctx(), client.ObjectKeyFromObject(secret), &corev1.Secret{})).To(Succeed())
}

// A mapping for a retired Secret would make it on every run and then delete it.
func TestDefaultMappings_NoneIsRetired(t *testing.T) {
	g := NewWithT(t)

	runtime := newTestRuntime(t, opclock.NewFakeClock(), operatorcontext.EnvironmentProd)
	for _, mapping := range DefaultMappings(runtime) {
		g.Expect(retiredSecrets).NotTo(ContainElement(mapping.objectKey()))
	}
}

func TestReconciler_StartExitsOnContextCancellation(t *testing.T) {
	g := NewWithT(t)

	mapping := KeyVaultSecretMapping{
		Name:      "test",
		Namespace: "default",
		FileName:  "secrets.json",
		Secrets:   []string{"secret-1"},
	}

	h := newTestHarness(t, []KeyVaultSecretMapping{mapping})
	h.kvClient.SetSecret(mapping.Secrets[0], "value-1")

	ctx, cancel := context.WithCancel(context.Background())

	done := make(chan error, 1)
	go func() {
		done <- h.reconciler.Start(ctx)
	}()

	// Cancel immediately - Start should exit
	cancel()

	select {
	case err := <-done:
		g.Expect(err).NotTo(HaveOccurred())
	case <-time.After(2 * time.Second):
		t.Fatal("Start did not exit after context cancellation")
	}
}
