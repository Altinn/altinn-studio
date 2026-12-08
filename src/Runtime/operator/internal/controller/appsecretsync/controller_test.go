package appsecretsync

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"testing"
	"time"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	"github.com/go-logr/zapr"
	"go.opentelemetry.io/otel"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"
	"go.uber.org/zap"
	"go.uber.org/zap/zapcore"
	"go.uber.org/zap/zaptest/observer"
	corev1 "k8s.io/api/core/v1"
	apiextensionsv1 "k8s.io/apiextensions-apiserver/pkg/apis/apiextensions/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	k8sruntime "k8s.io/apimachinery/pkg/runtime"
	"k8s.io/apimachinery/pkg/types"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/client/fake"
	"sigs.k8s.io/controller-runtime/pkg/client/interceptor"
	"sigs.k8s.io/controller-runtime/pkg/log"
	"sigs.k8s.io/controller-runtime/pkg/reconcile"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/environment"
	"altinn.studio/common/domain/serviceowner"

	"altinn.studio/operator/internal"
	"altinn.studio/operator/internal/apprelease"
	"altinn.studio/operator/internal/appsecrets"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/fakes"
	"altinn.studio/operator/internal/operatorcontext"
)

// The error types the tests expect, as errorType names them.
const (
	errorVaultRefused         = "vault_refused"
	errorDeploymentUnreadable = "app_release_deployment_unreadable"
)

const (
	appSecretsName = "ttd-some-app-deployment-app-secrets"
	fileName       = "secrets.json"
	// sentinel is a value in the vault and the credential's client secret, which must never be printed.
	sentinel = "sentinel-value-that-must-not-leak"
)

var credentialJSON = `{"kvSetting":{"SecretUri":"https://ttd.vault.azure.net/","ClientId":"client",` +
	`"ClientSecret":"` + sentinel + `","TenantId":"tenant"}}`

type harness struct {
	reconciler *Reconciler
	k8s        client.Client
	vault      *fakes.FakeKeyVaultClient
	clock      *opclock.FakeClock
	clients    int
}

func fakeClient(t *testing.T, objects ...client.Object) client.WithWatch {
	t.Helper()
	scheme := k8sruntime.NewScheme()
	for _, add := range []func(*k8sruntime.Scheme) error{corev1.AddToScheme, helmv2.AddToScheme} {
		if err := add(scheme); err != nil {
			t.Fatal(err)
		}
	}
	return fake.NewClientBuilder().WithScheme(scheme).WithObjects(objects...).
		WithStatusSubresource(&helmv2.HelmRelease{}).Build()
}

func newHarness(t *testing.T, objects ...client.Object) *harness {
	t.Helper()
	k8s := fakeClient(t, objects...)
	clock := opclock.NewFakeClock()
	runtime, err := internal.NewRuntime(t.Context(),
		internal.WithClock(clock),
		internal.WithOperatorContext(&operatorcontext.Context{Environment: operatorcontext.EnvironmentLocal}),
	)
	if err != nil {
		t.Fatal(err)
	}
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	h := &harness{k8s: k8s, vault: fakes.NewFakeKeyVaultClient(), clock: clock}
	h.reconciler = NewReconciler(runtime, k8s, k8s, contract,
		func(appsecrets.Credential) (appsecrets.SecretsClient, error) {
			h.clients++
			return h.vault.Client(), nil
		})
	return h
}

func credential() *corev1.Secret {
	return &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{Name: credentialSecretName, Namespace: namespace},
		Data:       map[string][]byte{credentialSecretKey: []byte(credentialJSON)},
	}
}

// helmRelease renders the HelmRelease of ttd/some-app on runtime version 9, with the app spec's secrets setting.
func helmRelease(t *testing.T, secrets string, tag string) *helmv2.HelmRelease {
	t.Helper()
	return helmReleaseOf(t, "some-app", secrets, tag)
}

// helmReleaseOf renders the HelmRelease of ttd's app on runtime version 9, with the app spec's secrets setting.
func helmReleaseOf(t *testing.T, appName, secrets, tag string) *helmv2.HelmRelease {
	t.Helper()
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	appSpec := `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{` + secrets + `}}`
	record, err := app.ReadReleaseRecord(map[string]string{
		contract.ImageLabels.RuntimeVersion:         "9",
		contract.ImageLabels.FormsAppLibraryVersion: "9.0.0",
		contract.ImageLabels.AppSpec:                appSpec,
	}, contract)
	if err != nil {
		t.Fatal(err)
	}
	onVersion, ok := record.(app.ReleaseOnRuntimeVersion)
	if !ok {
		t.Fatal("the record has no runtime version")
	}
	release, err := apprelease.Render(onVersion, apprelease.Deployment{
		Org:               serviceowner.MustParse("ttd"),
		App:               app.MustParseName(appName),
		Environment:       environment.MustParse("tt02"),
		StudioEnvironment: "prod",
		Image:             apprelease.Image{Repository: "registry/ttd-" + appName, Tag: tag},
		Deploy:            apprelease.Deploy{DeploymentID: "1", BuildID: "2"},
	}, "")
	if err != nil {
		t.Fatal(err)
	}
	release.UID = types.UID("helmrelease-uid-" + appName)
	return release
}

// rollout gives the release the status helm-controller records: whether it is suspended, the generation it observed,
// and the generation its Ready condition is at.
func (h *harness) rollout(t *testing.T, release *helmv2.HelmRelease, suspend bool, observed, readyObserved int64) {
	t.Helper()
	release.Spec.Suspend = suspend
	if err := h.k8s.Update(t.Context(), release); err != nil {
		t.Fatal(err)
	}
	release.Status.ObservedGeneration = observed
	release.Status.Conditions = []metav1.Condition{{
		Type: "Ready", Status: metav1.ConditionTrue, Reason: "Succeeded", LastTransitionTime: metav1.Now(),
		ObservedGeneration: readyObserved,
	}}
	if err := h.k8s.Status().Update(t.Context(), release); err != nil {
		t.Fatal(err)
	}
}

// withoutRuntimeVersion makes the release one without a runtime version, as a deploy of a v8 release writes it: no
// app release deployment, and chart values without a runtime version.
func withoutRuntimeVersion(t *testing.T, release *helmv2.HelmRelease) {
	t.Helper()
	delete(release.Annotations, apprelease.AppReleaseDeploymentAnnotation)
	var values map[string]any
	if err := json.Unmarshal(release.Spec.Values.Raw, &values); err != nil {
		t.Fatal(err)
	}
	if _, ok := values["runtimeVersion"]; !ok {
		t.Fatal("the release's values have no runtime version")
	}
	delete(values, "runtimeVersion")
	raw, err := json.Marshal(values)
	if err != nil {
		t.Fatal(err)
	}
	release.Spec.Values = &apiextensionsv1.JSON{Raw: raw}
}

// readyWithoutRuntimeVersion moves the release back to a release without a runtime version, and makes it Ready at
// its generation, as Flux does once the release has rolled out.
func (h *harness) readyWithoutRuntimeVersion(t *testing.T, release *helmv2.HelmRelease) *helmv2.HelmRelease {
	t.Helper()
	current := &helmv2.HelmRelease{}
	if err := h.k8s.Get(t.Context(), client.ObjectKeyFromObject(release), current); err != nil {
		t.Fatal(err)
	}
	withoutRuntimeVersion(t, current)
	if err := h.k8s.Update(t.Context(), current); err != nil {
		t.Fatal(err)
	}
	if err := h.k8s.Get(t.Context(), client.ObjectKeyFromObject(release), current); err != nil {
		t.Fatal(err)
	}
	current.Status.ObservedGeneration = current.Generation
	current.Status.Conditions = []metav1.Condition{{
		Type: "Ready", Status: metav1.ConditionTrue, Reason: "Succeeded", LastTransitionTime: metav1.Now(),
		ObservedGeneration: current.Generation,
	}}
	if err := h.k8s.Status().Update(t.Context(), current); err != nil {
		t.Fatal(err)
	}
	return current
}

func (h *harness) reconcile(t *testing.T, release *helmv2.HelmRelease) error {
	t.Helper()
	_, err := h.reconciler.Reconcile(
		t.Context(),
		reconcile.Request{NamespacedName: client.ObjectKeyFromObject(release)},
	)
	return err
}

func (h *harness) secret(t *testing.T) *corev1.Secret {
	t.Helper()
	secret := &corev1.Secret{}
	err := h.k8s.Get(t.Context(), client.ObjectKey{Namespace: namespace, Name: appSecretsName}, secret)
	if apierrors.IsNotFound(err) {
		return nil
	}
	if err != nil {
		t.Fatal(err)
	}
	return secret
}

func (h *harness) state(release *helmv2.HelmRelease) state {
	return h.reconciler.apps.states[client.ObjectKeyFromObject(release)]
}

// nextPoll moves the clock on by a poll interval, so that the next run lists the vault again.
func (h *harness) nextPoll() {
	h.clock.Advance(h.reconciler.pollInterval())
}

func assertFile(t *testing.T, secret *corev1.Secret, want string) {
	t.Helper()
	if secret == nil {
		t.Fatalf("no Secret, want one with %s", want)
	}
	if got := string(secret.Data[fileName]); got != want {
		t.Errorf("%s = %s, want %s", fileName, got, want)
	}
}

func TestReconcile_WritesTheSecretOfANewApp(t *testing.T) {
	release := helmRelease(t, `"secrets":{"names":["Shared-ApiKey"]}`, "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "own")
	h.vault.SetSecret("Shared-ApiKey", "shared")
	h.vault.SetSecret("Unlisted", "unlisted")

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	secret := h.secret(t)
	assertFile(t, secret, `{"ApiKey":"own","Shared-ApiKey":"shared"}`)
	if !metav1.IsControlledBy(secret, release) || *secret.OwnerReferences[0].BlockOwnerDeletion {
		t.Errorf("owners = %v, want the HelmRelease, without blocking its deletion", secret.OwnerReferences)
	}
	if secret.Labels[managedByLabel] != managedBy || secret.Labels[appLabel] != "some-app" {
		t.Errorf("labels = %v", secret.Labels)
	}
	if h.state(release) != stateCurrent {
		t.Errorf("state = %q, want %q", h.state(release), stateCurrent)
	}
}

func TestReconcile_WritesTheRestWhenAListedNameIsMissing(t *testing.T) {
	release := helmRelease(t, `"secrets":{"names":["Shared-ApiKey","Not-There"]}`, "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("Shared-ApiKey", "shared")

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	assertFile(t, h.secret(t), `{"Shared-ApiKey":"shared"}`)
	if h.state(release) != stateIncomplete {
		t.Errorf("state = %q, want %q", h.state(release), stateIncomplete)
	}
}

func TestReconcile_UpdatesTheSecretWhenTheVaultChanges(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "first")
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	h.vault.SetSecret("some-app--ApiKey", "second")
	h.vault.SetSecret("some-app--Other", "other")
	h.nextPoll()
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	assertFile(t, h.secret(t), `{"ApiKey":"second","Other":"other"}`)
}

func TestReconcile_ReadsTheVaultAgainForANewDeployment(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	h.vault.SetSecret("some-app--Added", "added")

	// The same deployment uses the latest listing, which does not have the secret yet.
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	assertFile(t, h.secret(t), `{}`)

	if err := h.reconcile(t, h.deploy(t, release, "v2")); err != nil {
		t.Fatal(err)
	}
	assertFile(t, h.secret(t), `{"Added":"added"}`)
}

// deploy puts a new deployment of the release on its HelmRelease.
func (h *harness) deploy(t *testing.T, release *helmv2.HelmRelease, tag string) *helmv2.HelmRelease {
	t.Helper()
	current := &helmv2.HelmRelease{}
	if err := h.k8s.Get(t.Context(), client.ObjectKeyFromObject(release), current); err != nil {
		t.Fatal(err)
	}
	current.Annotations = helmRelease(t, "", tag).Annotations
	if err := h.k8s.Update(t.Context(), current); err != nil {
		t.Fatal(err)
	}
	return current
}

// The runs share a listing until it is a poll interval old, so the vault is listed once an interval, not once an app.
// A failed listing is shared too, so no run writes from the listing before it: the vault may have refused the operator
// since. Only the run that listed the vault fails, and the others run again once the next listing is due.
func TestReconcile_ListsTheVaultOnceAPollInterval(t *testing.T) {
	first := helmRelease(t, "", "v1")
	second := helmReleaseOf(t, "other-app", "", "v1")
	h := newHarness(t, credential(), first, second)
	h.vault.SetSecret("some-app--ApiKey", "first")
	for _, release := range []*helmv2.HelmRelease{first, second} {
		if err := h.reconcile(t, release); err != nil {
			t.Fatal(err)
		}
	}
	lists := h.vault.Lists()

	h.vault.SetSecret("some-app--ApiKey", "second")
	h.nextPoll()
	for _, release := range []*helmv2.HelmRelease{second, first} {
		if err := h.reconcile(t, release); err != nil {
			t.Fatal(err)
		}
	}
	if got := h.vault.Lists() - lists; got != 1 {
		t.Errorf("listed the vault %d times in a poll interval, want once", got)
	}
	assertFile(t, h.secret(t), `{"ApiKey":"second"}`)

	listed := h.reconciler.vault.lastListed.Load()
	h.vault.SetSecret("some-app--ApiKey", "third")
	h.vault.SetListError(0, fakes.ForbiddenError())
	h.nextPoll()
	if err := h.reconcile(t, second); errorType(err) != errorVaultRefused {
		t.Errorf("the run that listed the vault: error = %v, want vault_refused", err)
	}
	result, err := h.reconciler.Reconcile(t.Context(),
		reconcile.Request{NamespacedName: client.ObjectKeyFromObject(first)})
	if err != nil || result.RequeueAfter != h.reconciler.pollInterval() {
		t.Errorf("the run after it: error = %v, runs again after %s, want no error and the poll interval",
			err, result.RequeueAfter)
	}
	if got := h.vault.Lists() - lists; got != 2 {
		t.Errorf("listed the vault %d times in two poll intervals, want twice", got)
	}
	assertFile(t, h.secret(t), `{"ApiKey":"second"}`)
	if h.state(first) != stateKept || h.reconciler.vault.lastListed.Load() != listed {
		t.Errorf("state = %q, and the vault's age restarted, want the app kept and the age from the last success",
			h.state(first))
	}
}

// A failed run is tried again sooner than the default's 16 minutes: within a poll interval, which is how long a
// listing is kept.
func TestFailureRateLimiter_WaitsAtMostAPollInterval(t *testing.T) {
	limiter := failureRateLimiter(time.Minute)
	request := reconcile.Request{NamespacedName: types.NamespacedName{Namespace: namespace, Name: "app"}}
	if first := limiter.When(request); first != time.Second {
		t.Errorf("first wait = %s, want 1s", first)
	}
	var last time.Duration
	for range 20 {
		last = limiter.When(request)
	}
	if last != time.Minute {
		t.Errorf("wait after 20 failures = %s, want the poll interval", last)
	}
}

func TestReconcile_KeepsTheSecretWhenTheVaultFails(t *testing.T) {
	for _, tt := range []struct {
		fail      func(*fakes.FakeKeyVaultClient)
		errorType string
		name      string
	}{
		{
			name:      "listing refused",
			fail:      func(v *fakes.FakeKeyVaultClient) { v.SetListError(0, fakes.ForbiddenError()) },
			errorType: errorVaultRefused,
		},
		{
			name:      "no answer",
			fail:      func(v *fakes.FakeKeyVaultClient) { v.SetListError(0, fakes.TransientError()) },
			errorType: "vault_unreachable",
		},
		{
			name: "one secret unreadable",
			fail: func(v *fakes.FakeKeyVaultClient) {
				v.SetSecret("some-app--ApiKey", "second")
				v.SetError("some-app--ApiKey", fakes.ServerError())
			},
			errorType: "secret_unreadable",
		},
	} {
		t.Run(tt.name, func(t *testing.T) {
			release := helmRelease(t, "", "v1")
			h := newHarness(t, credential(), release)
			h.vault.SetSecret("some-app--ApiKey", "first")
			if err := h.reconcile(t, release); err != nil {
				t.Fatal(err)
			}

			tt.fail(h.vault)
			h.clock.Advance(time.Hour)
			err := h.reconcile(t, release)

			if err == nil || errorType(err) != tt.errorType {
				t.Errorf("error = %v (%s), want %s", err, errorType(err), tt.errorType)
			}
			assertFile(t, h.secret(t), `{"ApiKey":"first"}`)
			if h.state(release) != stateKept {
				t.Errorf("state = %q, want %q", h.state(release), stateKept)
			}
		})
	}
}

func TestReconcile_WritesNoSecretOfANewAppWhenTheVaultFails(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetListError(0, fakes.ForbiddenError())

	if err := h.reconcile(t, release); err == nil {
		t.Fatal("want an error")
	}

	if h.secret(t) != nil {
		t.Error("a Secret was written, want none, so that the app's pods wait")
	}
	if h.state(release) != stateWaiting {
		t.Errorf("state = %q, want %q", h.state(release), stateWaiting)
	}
}

func TestReconcile_WithoutACredential(t *testing.T) {
	release := helmRelease(t, `"secrets":{"names":["Shared-ApiKey"]}`, "v1")
	h := newHarness(t, release)

	// A new app gets an empty file, so that its pods start.
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	assertFile(t, h.secret(t), `{}`)

	// An app with a Secret keeps it.
	secret := h.secret(t)
	secret.Data[fileName] = []byte(`{"ApiKey":"kept"}`)
	if err := h.k8s.Update(t.Context(), secret); err != nil {
		t.Fatal(err)
	}
	err := h.reconcile(t, release)
	if errorType(err) != "credential_missing" {
		t.Errorf("error = %v, want credential_missing", err)
	}
	assertFile(t, h.secret(t), `{"ApiKey":"kept"}`)
}

// The manager's cache can show no credential when the API server has one. A new app gets no file without secrets
// before the API server says so too.
func TestReconcile_AsksTheAPIServerBeforeANewAppGetsNoSecrets(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, release)
	h.reconciler.apiReader = fakeClient(t, credential())
	h.vault.SetListError(0, fakes.ForbiddenError())

	err := h.reconcile(t, release)

	if errorType(err) != errorVaultRefused {
		t.Errorf("error = %v, want vault_refused", err)
	}
	if h.secret(t) != nil {
		t.Error("a Secret was written, want none, so that the app's pods wait")
	}
}

func TestReconcile_RefusesACredentialItCannotRead(t *testing.T) {
	release := helmRelease(t, "", "v1")
	broken := credential()
	broken.Data[credentialSecretKey] = []byte(`{"kvSetting":{"SecretUri":"https://ttd.vault.azure.net/"}}`)
	h := newHarness(t, broken, release)

	err := h.reconcile(t, release)

	if errorType(err) != "credential_invalid" || h.secret(t) != nil {
		t.Errorf("error = %v, Secret %v, want credential_invalid and no Secret", err, h.secret(t))
	}
}

// A run writes from the vault of the cluster's credential as the run reads it. When the credential changed, the run
// makes a client of the new one and lists its vault, though the latest listing is not a poll interval old.
func TestReconcile_MakesANewClientWhenTheCredentialChanges(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	for range 2 {
		if err := h.reconcile(t, release); err != nil {
			t.Fatal(err)
		}
	}
	rotated := credential()
	rotated.Data[credentialSecretKey] = []byte(strings.Replace(credentialJSON, sentinel, "rotated", 1))
	if err := h.k8s.Update(t.Context(), rotated); err != nil {
		t.Fatal(err)
	}
	h.vault.SetSecret("some-app--ApiKey", "from the new credential's vault")
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	if h.clients != 2 {
		t.Errorf("made %d clients, want 2", h.clients)
	}
	assertFile(t, h.secret(t), `{"ApiKey":"from the new credential's vault"}`)
}

func TestReconcile_LeavesASecretThatIsNotItsOwn(t *testing.T) {
	release := helmRelease(t, "", "v1")
	other := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{Name: appSecretsName, Namespace: namespace},
		Data:       map[string][]byte{"other": []byte("data")},
	}
	h := newHarness(t, credential(), release, other)

	err := h.reconcile(t, release)

	// Tried again, since the other Secret's deletion starts no run.
	if errors.Is(err, reconcile.TerminalError(nil)) || errorType(err) != "secret_not_owned" {
		t.Errorf("error = %v, want secret_not_owned, tried again", err)
	}
	if got := h.secret(t).Data; string(got["other"]) != "data" || len(got) != 1 {
		t.Errorf("the Secret changed: %v", got)
	}
}

// A file larger than a Secret holds is written once the vault's secrets fit, so the run is tried again.
func TestReconcile_WritesNoSecretWhenTheFileIsTooLarge(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--Large", strings.Repeat("x", maxSecretSize))

	err := h.reconcile(t, release)

	if errorType(err) != "too_large" || errors.Is(err, reconcile.TerminalError(nil)) || h.secret(t) != nil {
		t.Errorf("error = %v, want too_large, tried again, and no Secret", err)
	}
}

func TestReconcile_RefusesADeploymentItCannotRead(t *testing.T) {
	release := helmRelease(t, "", "v1")
	release.Annotations[apprelease.AppReleaseDeploymentAnnotation] = `{"apiVersion":"resources.altinn.studio/v2","kind":"AppReleaseDeployment"}`
	h := newHarness(t, credential(), release)

	err := h.reconcile(t, release)

	if !errors.Is(err, reconcile.TerminalError(nil)) || errorType(err) != errorDeploymentUnreadable {
		t.Errorf("error = %v, want a terminal app_release_deployment_unreadable", err)
	}
	if h.secret(t) != nil || h.state(release) != stateWaiting {
		t.Errorf("want no Secret and the app waiting, got state %q", h.state(release))
	}
}

func TestReconcile_DeletesTheSecretOnceAReleaseWithoutARuntimeVersionIsReady(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	current := &helmv2.HelmRelease{}
	if err := h.k8s.Get(t.Context(), client.ObjectKeyFromObject(release), current); err != nil {
		t.Fatal(err)
	}
	withoutRuntimeVersion(t, current)
	if err := h.k8s.Update(t.Context(), current); err != nil {
		t.Fatal(err)
	}
	if err := h.k8s.Get(t.Context(), client.ObjectKeyFromObject(release), current); err != nil {
		t.Fatal(err)
	}

	// While the release without a runtime version rolls out, v9 pods still mount the Secret. It has rolled out when
	// helm-controller has observed its generation and its Ready condition is at that generation. A suspended release
	// is not rolled out: helm-controller records its generation as observed, and leaves Ready as it was.
	if err := h.reconcile(t, current); err != nil {
		t.Fatal(err)
	}
	if h.secret(t) == nil {
		t.Fatal("the Secret was deleted before the release was ready")
	}
	generation := current.Generation
	for _, notYet := range []struct {
		name                    string
		observed, readyObserved int64
		suspend                 bool
	}{
		{name: "ready at the generation before", observed: generation - 1, readyObserved: generation - 1},
		{name: "ready before, generation observed", observed: generation, readyObserved: generation - 1},
		{name: "suspended", observed: generation, readyObserved: generation, suspend: true},
	} {
		h.rollout(t, current, notYet.suspend, notYet.observed, notYet.readyObserved)
		if err := h.reconcile(t, current); err != nil {
			t.Fatal(err)
		}
		if h.secret(t) == nil {
			t.Fatalf("the Secret was deleted while the release was %s", notYet.name)
		}
	}

	h.rollout(t, current, false, generation, generation)
	if err := h.reconcile(t, current); err != nil {
		t.Fatal(err)
	}
	if h.secret(t) != nil {
		t.Error("the Secret is still there")
	}
	if h.state(release) != "" {
		t.Errorf("state = %q, want the app forgotten", h.state(release))
	}
}

// intercept puts funcs between the reconciler and the API server, whose objects the harness and the reconciler's
// apiReader still see as they are.
func (h *harness) intercept(t *testing.T, funcs interceptor.Funcs) {
	t.Helper()
	k8s, ok := h.k8s.(client.WithWatch)
	if !ok {
		t.Fatal("the harness's client cannot be intercepted")
	}
	h.reconciler.k8sClient = interceptor.NewClient(k8s, funcs)
}

var errModified = errors.New("the object has been modified")

func conflict(name string) *apierrors.StatusError {
	return apierrors.NewConflict(corev1.Resource("secrets"), name, errModified)
}

// An update that conflicts with another change is tried again, on the Secret as the API server has it.
func TestReconcile_UpdatesAgainAfterAConflict(t *testing.T) {
	for _, tt := range []struct {
		name      string
		conflicts int
		wantErr   bool
	}{
		{name: "one conflict", conflicts: 1},
		{name: "a conflict every time", conflicts: maxUpdateRetries, wantErr: true},
	} {
		t.Run(tt.name, func(t *testing.T) {
			release := helmRelease(t, "", "v1")
			h := newHarness(t, credential(), release)
			h.vault.SetSecret("some-app--ApiKey", "first")
			if err := h.reconcile(t, release); err != nil {
				t.Fatal(err)
			}
			h.vault.SetSecret("some-app--ApiKey", "second")
			h.clock.Advance(time.Hour)
			updates := 0
			h.intercept(t, interceptor.Funcs{
				Update: func(ctx context.Context, c client.WithWatch, obj client.Object, opts ...client.UpdateOption) error {
					updates++
					if updates <= tt.conflicts {
						return conflict(obj.GetName())
					}
					return c.Update(ctx, obj, opts...)
				},
			})

			err := h.reconcile(t, release)

			if tt.wantErr {
				if !errors.Is(err, errUpdateRetryExhausted) || updates != maxUpdateRetries {
					t.Errorf("error = %v after %d updates, want %v after %d", err, updates, errUpdateRetryExhausted,
						maxUpdateRetries)
				}
				assertFile(t, h.secret(t), `{"ApiKey":"first"}`)
				return
			}
			if err != nil {
				t.Fatal(err)
			}
			assertFile(t, h.secret(t), `{"ApiKey":"second"}`)
		})
	}
}

// When the cache has not seen the app's Secret yet, the create finds it, and the run updates it instead.
func TestReconcile_UpdatesASecretTheCacheHasNotSeen(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "first")
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	h.vault.SetSecret("some-app--ApiKey", "second")
	h.clock.Advance(time.Hour)
	h.intercept(t, interceptor.Funcs{
		Get: func(ctx context.Context, c client.WithWatch, key client.ObjectKey, obj client.Object,
			opts ...client.GetOption,
		) error {
			if key.Name == appSecretsName {
				return apierrors.NewNotFound(corev1.Resource("secrets"), key.Name)
			}
			return c.Get(ctx, key, obj, opts...)
		},
	})

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	assertFile(t, h.secret(t), `{"ApiKey":"second"}`)
}

// A run gives the Secret the labels it lacks, as when an earlier operator wrote it without them.
func TestReconcile_PutsBackItsLabels(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	secret := h.secret(t)
	delete(secret.Labels, managedByLabel)
	if err := h.k8s.Update(t.Context(), secret); err != nil {
		t.Fatal(err)
	}

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	if got := h.secret(t).Labels[managedByLabel]; got != managedBy {
		t.Errorf("%s = %q, want %q", managedByLabel, got, managedBy)
	}
}

// The chart mounts <release>-deployment, cut to 63 characters, with -app-secrets after it. Helm takes release names of
// up to 53 characters.
func TestSecretName_IsTheChartsName(t *testing.T) {
	for release, want := range map[string]string{
		"ttd-some-app":          "ttd-some-app-deployment-app-secrets",
		strings.Repeat("a", 53): strings.Repeat("a", 53) + "-deploymen-app-secrets",
		strings.Repeat("a", 52): strings.Repeat("a", 52) + "-deployment-app-secrets",
	} {
		if got := secretName(release); got != want {
			t.Errorf("secretName(%q) = %q, want %q", release, got, want)
		}
	}
}

// A release back without a runtime version deletes its own Secret only. The operator's label is also on other apps'
// Secrets, and on Secrets without an owner, such as apps-runtime-telemetry-env, which secretsync writes for all apps.
func TestReconcile_DeletesOnlyTheSecretOfTheReleaseWithoutARuntimeVersion(t *testing.T) {
	moved := helmRelease(t, "", "v1")
	other := helmReleaseOf(t, "other-app", "", "v1")
	unowned := &corev1.Secret{ObjectMeta: metav1.ObjectMeta{
		Name: "apps-runtime-telemetry-env", Namespace: namespace, Labels: map[string]string{managedByLabel: managedBy},
	}}
	h := newHarness(t, credential(), moved, other, unowned)
	for _, release := range []*helmv2.HelmRelease{moved, other} {
		if err := h.reconcile(t, release); err != nil {
			t.Fatal(err)
		}
	}

	if err := h.reconcile(t, h.readyWithoutRuntimeVersion(t, moved)); err != nil {
		t.Fatal(err)
	}

	if h.secret(t) != nil {
		t.Error("the Secret of the release without a runtime version is still there")
	}
	for _, name := range []string{"ttd-other-app-deployment-app-secrets", unowned.Name} {
		key := client.ObjectKey{Namespace: namespace, Name: name}
		if err := h.k8s.Get(t.Context(), key, &corev1.Secret{}); err != nil {
			t.Errorf("the Secret %s: %v", name, err)
		}
	}
}

// An undeployed app's HelmRelease is gone, and Kubernetes deletes its Secret with it. The run forgets the app, so the
// gauge of apps no longer counts it.
func TestReconcile_ForgetsAnAppWhoseHelmReleaseIsGone(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	if err := h.k8s.Delete(t.Context(), release); err != nil {
		t.Fatal(err)
	}

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	if h.state(release) != "" {
		t.Errorf("state = %q, want the app forgotten", h.state(release))
	}
}

// A release on a runtime version this operator's contract does not have yet, as when the deploy's renderer is newer
// than the operator, waits without a Secret until a release or the operator changes.
func TestReconcile_WaitsOnARuntimeVersionItDoesNotKnow(t *testing.T) {
	release := helmRelease(t, "", "v1")
	var document map[string]any
	annotation := []byte(release.Annotations[apprelease.AppReleaseDeploymentAnnotation])
	if err := json.Unmarshal(annotation, &document); err != nil {
		t.Fatal(err)
	}
	spec, ok := document["spec"].(map[string]any)
	if !ok || spec["runtimeVersion"] == nil {
		t.Fatalf("the annotation has no runtime version: %v", document)
	}
	spec["runtimeVersion"] = 99
	annotation, err := json.Marshal(document)
	if err != nil {
		t.Fatal(err)
	}
	release.Annotations[apprelease.AppReleaseDeploymentAnnotation] = string(annotation)
	h := newHarness(t, credential(), release)

	err = h.reconcile(t, release)

	if !errors.Is(err, reconcile.TerminalError(nil)) || errorType(err) != errorDeploymentUnreadable {
		t.Errorf("error = %v, want a terminal app_release_deployment_unreadable", err)
	}
	if h.secret(t) != nil || h.state(release) != stateWaiting {
		t.Errorf("want no Secret and the app waiting, got state %q", h.state(release))
	}
}

// A credential Secret with the settings under another key, such as appsettings.json, is a credential the operator
// cannot read. A new app waits, and the run is tried again.
func TestReconcile_RefusesACredentialSecretWithoutItsKey(t *testing.T) {
	release := helmRelease(t, "", "v1")
	wrongKey := credential()
	wrongKey.Data = map[string][]byte{"appsettings.json": []byte(credentialJSON)}
	h := newHarness(t, wrongKey, release)

	err := h.reconcile(t, release)

	if errorType(err) != "credential_invalid" || errors.Is(err, reconcile.TerminalError(nil)) {
		t.Errorf("error = %v, want credential_invalid, tried again", err)
	}
	if h.secret(t) != nil || h.state(release) != stateWaiting {
		t.Errorf("want no Secret and the app waiting, got state %q", h.state(release))
	}
	if h.clients != 0 {
		t.Errorf("made %d clients, want none", h.clients)
	}
}

// The Secret to delete is the one the chart mounts for the release, found by its name, so a label someone removed does
// not keep it.
func TestReconcile_DeletesTheSecretWithoutItsLabel(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	secret := h.secret(t)
	delete(secret.Labels, managedByLabel)
	if err := h.k8s.Update(t.Context(), secret); err != nil {
		t.Fatal(err)
	}

	if err := h.reconcile(t, h.readyWithoutRuntimeVersion(t, release)); err != nil {
		t.Fatal(err)
	}

	if h.secret(t) != nil {
		t.Error("the Secret is still there")
	}
}

// Without a credential, only a new app gets an empty file. When the create finds the app's Secret, which the cache had
// not seen yet, the Secret stays as it is.
func TestReconcile_KeepsASecretTheCacheHasNotSeenWithoutACredential(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "first")
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	if err := h.k8s.Delete(t.Context(), credential()); err != nil {
		t.Fatal(err)
	}
	h.intercept(t, interceptor.Funcs{
		Get: func(ctx context.Context, c client.WithWatch, key client.ObjectKey, obj client.Object,
			opts ...client.GetOption,
		) error {
			if key.Name == appSecretsName {
				return apierrors.NewNotFound(corev1.Resource("secrets"), key.Name)
			}
			return c.Get(ctx, key, obj, opts...)
		},
	})

	err := h.reconcile(t, release)

	if errorType(err) != "credential_missing" {
		t.Errorf("error = %v, want credential_missing", err)
	}
	assertFile(t, h.secret(t), `{"ApiKey":"first"}`)
	if h.state(release) != stateKept {
		t.Errorf("state = %q, want %q", h.state(release), stateKept)
	}
}

// A run that writes nothing keeps the app's Secret, and the gauge counts the app as kept, not as waiting.
func TestReconcile_KeepsTheSecretOfADeploymentItCannotRead(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	current := &helmv2.HelmRelease{}
	if err := h.k8s.Get(t.Context(), client.ObjectKeyFromObject(release), current); err != nil {
		t.Fatal(err)
	}
	current.Annotations[apprelease.AppReleaseDeploymentAnnotation] =
		`{"apiVersion":"resources.altinn.studio/v2","kind":"AppReleaseDeployment"}`
	if err := h.k8s.Update(t.Context(), current); err != nil {
		t.Fatal(err)
	}

	err := h.reconcile(t, current)

	if errorType(err) != errorDeploymentUnreadable {
		t.Errorf("error = %v, want app_release_deployment_unreadable", err)
	}
	if h.secret(t) == nil || h.state(release) != stateKept {
		t.Errorf("want the Secret kept, got state %q", h.state(release))
	}
}

// A v9 app runs again every poll interval, which lists the vault again. A release without a runtime version does not.
func TestReconcile_RunsAnAppAgainEveryPollInterval(t *testing.T) {
	release := helmRelease(t, "", "v1")
	h := newHarness(t, credential(), release)
	request := reconcile.Request{NamespacedName: client.ObjectKeyFromObject(release)}

	result, err := h.reconciler.Reconcile(t.Context(), request)
	if err != nil {
		t.Fatal(err)
	}
	if result.RequeueAfter != h.reconciler.pollInterval() {
		t.Errorf("runs again after %s, want the poll interval %s", result.RequeueAfter, h.reconciler.pollInterval())
	}

	h.readyWithoutRuntimeVersion(t, release)
	if result, err = h.reconciler.Reconcile(t.Context(), request); err != nil {
		t.Fatal(err)
	}
	if result.RequeueAfter != 0 {
		t.Errorf("a release without a runtime version runs again after %s, want never", result.RequeueAfter)
	}
}

// TestValues_NeverReachLogsSpansOrErrors runs every outcome with a sentinel as a value in the vault and as the
// credential's client secret, and checks the logs, the spans and the errors.
//
//nolint:paralleltest // The test replaces the global tracer provider.
func TestValues_NeverReachLogsSpansOrErrors(t *testing.T) {
	recorder := tracetest.NewSpanRecorder()
	previous := otel.GetTracerProvider()
	otel.SetTracerProvider(sdktrace.NewTracerProvider(sdktrace.WithSpanProcessor(recorder)))
	t.Cleanup(func() { otel.SetTracerProvider(previous) })
	core, logs := observer.New(zapcore.DebugLevel)
	ctx := log.IntoContext(t.Context(), zapr.NewLogger(zap.New(core)))

	var errs []error
	run := func(h *harness, release *helmv2.HelmRelease) {
		_, err := h.reconciler.Reconcile(ctx, reconcile.Request{NamespacedName: client.ObjectKeyFromObject(release)})
		errs = append(errs, err)
		h.nextPoll()
	}

	release := helmRelease(t, `"secrets":{"names":["Not-There"]}`, "v1")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", sentinel)
	run(h, release)
	h.vault.SetSecret("some-app--ApiKey", sentinel+"2")
	h.vault.SetError("some-app--ApiKey", fakes.ServerError())
	run(h, release)
	h.vault.SetListError(0, fakes.ForbiddenError())
	run(h, release)
	h.vault.SetListError(0, nil)
	h.vault.ClearError("some-app--ApiKey")
	h.vault.SetSecret("some-app--Large", sentinel+strings.Repeat("x", maxSecretSize))
	run(h, release)

	broken := credential()
	broken.Data[credentialSecretKey] = []byte(strings.Replace(credentialJSON, "https://", "http://", 1))
	run(newHarness(t, broken, release), release)

	var printed strings.Builder
	for _, err := range errs {
		fmt.Fprintf(&printed, "%v\n%+v\n", err, err)
	}
	for _, entry := range logs.All() {
		fmt.Fprintf(&printed, "%s %v\n", entry.Message, entry.ContextMap())
	}
	for _, span := range recorder.Ended() {
		fmt.Fprintf(&printed, "%s %v %v %v\n", span.Name(), span.Attributes(), span.Status(), span.Events())
	}
	if strings.Contains(printed.String(), sentinel) {
		t.Errorf("a value was printed:\n%s", printed.String())
	}
	if !strings.Contains(printed.String(), "Not-There") || len(recorder.Ended()) < 5 {
		t.Errorf("the test saw too little:\n%s", printed.String())
	}
}

// The gauge of apps counts each app once, in its latest state, and no longer once it is forgotten.
func TestAppStates_CountEachAppOnce(t *testing.T) {
	apps := newAppStates()
	first := types.NamespacedName{Namespace: namespace, Name: "first"}
	second := types.NamespacedName{Namespace: namespace, Name: "second"}

	apps.set(first, stateWaiting)
	apps.set(first, stateCurrent)
	apps.set(second, stateKept)
	apps.forget(second)
	apps.forget(second)

	for value, want := range map[state]int64{stateCurrent: 1, stateWaiting: 0, stateKept: 0, stateIncomplete: 0} {
		if got := apps.counts[value].Load(); got != want {
			t.Errorf("%s = %d, want %d", value, got, want)
		}
	}
}
