package appsecretsync

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
	"strconv"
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
func helmRelease(t *testing.T, secrets string) *helmv2.HelmRelease {
	t.Helper()
	return helmReleaseOf(t, "some-app", secrets, "v1")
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

// refresh lists the vault as the refresher does every poll interval, and publishes the outcome for the runs.
func (h *harness) refresh(t *testing.T) {
	t.Helper()
	h.reconciler.refresher.refresh(t.Context())
}

// errorTypeOf is the error type of err, or nothing without one.
func errorTypeOf(err error) string {
	if err == nil {
		return ""
	}
	return errorType(err)
}

// vaultErr is why the latest refresh has no listing.
func (h *harness) vaultErr() error {
	return h.reconciler.refresher.latest.Load().err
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
	release := helmRelease(t, `"secrets":{"names":["Shared-ApiKey"]}`)
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "own")
	h.vault.SetSecret("Shared-ApiKey", "shared")
	h.vault.SetSecret("Unlisted", "unlisted")

	h.refresh(t)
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
	release := helmRelease(t, `"secrets":{"names":["Shared-ApiKey","Not-There"]}`)
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("Shared-ApiKey", "shared")

	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	assertFile(t, h.secret(t), `{"Shared-ApiKey":"shared"}`)
	if h.state(release) != stateIncomplete {
		t.Errorf("state = %q, want %q", h.state(release), stateIncomplete)
	}
}

func TestReconcile_UpdatesTheSecretWhenTheVaultChanges(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "first")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	h.vault.SetSecret("some-app--ApiKey", "second")
	h.vault.SetSecret("some-app--Other", "other")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	assertFile(t, h.secret(t), `{"ApiKey":"second","Other":"other"}`)
}

// The refresher runs every v9 app again when the vault's outcome changes: its listing, or whether it answered. A
// refresh that changes nothing runs no app, and a release without a runtime version is never run by it.
func TestRefresh_RunsEveryAppWhenTheOutcomeChanges(t *testing.T) {
	v9 := helmRelease(t, "")
	v8 := &helmv2.HelmRelease{ObjectMeta: metav1.ObjectMeta{Name: "ttd-v8-app-prod", Namespace: namespace}}
	h := newHarness(t, credential(), v9, v8)
	queued := func() []string {
		var names []string
		for len(h.reconciler.refresher.events) > 0 {
			names = append(names, (<-h.reconciler.refresher.events).Object.Name)
		}
		return names
	}

	for _, step := range []struct {
		change func()
		name   string
		runs   bool
	}{
		{name: "the first listing", change: func() {}, runs: true},
		{name: "nothing changed", change: func() {}},
		{name: "a value changed", change: func() { h.vault.SetSecret("some-app--ApiKey", "value") }, runs: true},
		{name: "the vault failed", change: func() { h.vault.SetListError(0, fakes.ForbiddenError()) }, runs: true},
		{name: "the vault still fails", change: func() {}},
		{name: "the vault answered", change: func() { h.vault.SetListError(0, nil) }, runs: true},
		{name: "a value cannot be read", change: func() {
			h.vault.SetSecret("some-app--ApiKey", "updated")
			h.vault.SetError("some-app--ApiKey", fakes.ServerError())
		}, runs: true},
		{name: "the value still cannot be read", change: func() {}},
	} {
		step.change()
		h.refresh(t)
		want := []string(nil)
		if step.runs {
			want = []string{v9.Name}
		}
		if got := queued(); !slices.Equal(got, want) {
			t.Errorf("%s: queued %v, want %v", step.name, got, want)
		}
	}
}

// When the vault fails, an app keeps its Secret. A failed refresh fails no run: the refresher reports it, and runs the
// apps again once the vault answers. A secret whose value the vault does not give fails the runs of the apps that read
// it.
func TestReconcile_KeepsTheSecretWhenTheVaultFails(t *testing.T) {
	for _, tt := range []struct {
		fail         func(*fakes.FakeKeyVaultClient)
		name         string
		refreshError string
		runError     string
	}{
		{
			name:         "listing refused",
			fail:         func(v *fakes.FakeKeyVaultClient) { v.SetListError(0, fakes.ForbiddenError()) },
			refreshError: errorVaultRefused,
		},
		{
			name:         "no answer",
			fail:         func(v *fakes.FakeKeyVaultClient) { v.SetListError(0, fakes.TransientError()) },
			refreshError: "vault_unreachable",
		},
		{
			name: "one secret unreadable",
			fail: func(v *fakes.FakeKeyVaultClient) {
				v.SetSecret("some-app--ApiKey", "second")
				v.SetError("some-app--ApiKey", fakes.ServerError())
			},
			runError: "secret_unreadable",
		},
	} {
		t.Run(tt.name, func(t *testing.T) {
			release := helmRelease(t, "")
			h := newHarness(t, credential(), release)
			h.vault.SetSecret("some-app--ApiKey", "first")
			h.refresh(t)
			if err := h.reconcile(t, release); err != nil {
				t.Fatal(err)
			}

			listed := h.reconciler.refresher.latest.Load().lastListed
			h.clock.Advance(time.Minute)
			tt.fail(h.vault)
			h.refresh(t)
			err := h.reconcile(t, release)

			lastListed := h.reconciler.refresher.latest.Load().lastListed
			if tt.refreshError != "" && !lastListed.Equal(listed) {
				t.Errorf("last listed at %s, want the last successful listing's %s", lastListed, listed)
			}

			if got := errorTypeOf(h.vaultErr()); got != tt.refreshError {
				t.Errorf("refresh error = %v (%s), want %q", h.vaultErr(), got, tt.refreshError)
			}
			if got := errorTypeOf(err); got != tt.runError {
				t.Errorf("run error = %v (%s), want %q", err, got, tt.runError)
			}
			assertFile(t, h.secret(t), `{"ApiKey":"first"}`)
			if h.state(release) != stateKept {
				t.Errorf("state = %q, want %q", h.state(release), stateKept)
			}
		})
	}
}

// A run never calls the vault. Before the refresher's first listing, it writes nothing, and the refresher runs the app
// again once it has listed the vault.
func TestReconcile_WritesNothingBeforeTheFirstListing(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "value")

	if err := h.reconcile(t, release); err != nil {
		t.Errorf("error = %v, want none", err)
	}

	if h.secret(t) != nil || h.state(release) != stateWaiting {
		t.Errorf("want no Secret and the app waiting, got state %q", h.state(release))
	}
	if h.vault.Lists() != 0 || h.vault.Gets("some-app--ApiKey") != 0 || h.clients != 0 {
		t.Errorf("the run called the vault: %d listings, %d reads, %d clients", h.vault.Lists(),
			h.vault.Gets("some-app--ApiKey"), h.clients)
	}
}

func TestReconcile_WritesNoSecretOfANewAppWhenTheVaultFails(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.vault.SetListError(0, fakes.ForbiddenError())
	h.refresh(t)

	if err := h.reconcile(t, release); err != nil {
		t.Errorf("error = %v, want none, since the refresher reports the vault's", err)
	}

	if h.secret(t) != nil {
		t.Error("a Secret was written, want none, so that the app's pods wait")
	}
	if h.state(release) != stateWaiting {
		t.Errorf("state = %q, want %q", h.state(release), stateWaiting)
	}
}

// A cluster without a vault credential is broken. Its refreshes fail, and its runs write nothing: an app keeps its
// Secret, and a new app waits.
func TestReconcile_WritesNothingWithoutACredential(t *testing.T) {
	release := helmRelease(t, "")
	newApp := helmReleaseOf(t, "other-app", "", "v1")
	h := newHarness(t, credential(), release, newApp)
	h.vault.SetSecret("some-app--ApiKey", "kept")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	if err := h.k8s.Delete(t.Context(), credential()); err != nil {
		t.Fatal(err)
	}

	h.refresh(t)
	for _, run := range []*helmv2.HelmRelease{release, newApp} {
		if err := h.reconcile(t, run); err != nil {
			t.Errorf("%s: error = %v, want none, since the refresher reports the credential's", run.Name, err)
		}
	}

	if got := errorTypeOf(h.vaultErr()); got != "credential_missing" {
		t.Errorf("refresh error = %v, want credential_missing", h.vaultErr())
	}
	assertFile(t, h.secret(t), `{"ApiKey":"kept"}`)
	key := client.ObjectKey{Namespace: namespace, Name: "ttd-other-app-deployment-app-secrets"}
	if err := h.k8s.Get(t.Context(), key, &corev1.Secret{}); !apierrors.IsNotFound(err) {
		t.Errorf("the new app's Secret: %v, want none, so that its pods wait", err)
	}
	if h.state(release) != stateKept || h.state(newApp) != stateWaiting {
		t.Errorf("states = %q and %q, want kept and waiting", h.state(release), h.state(newApp))
	}
}

func TestRefresh_RefusesACredentialItCannotRead(t *testing.T) {
	release := helmRelease(t, "")
	broken := credential()
	broken.Data[credentialSecretKey] = []byte(`{"kvSetting":{"SecretUri":"https://ttd.vault.azure.net/"}}`)
	h := newHarness(t, broken, release)

	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	if got := errorTypeOf(h.vaultErr()); got != "credential_invalid" || h.secret(t) != nil {
		t.Errorf("refresh error = %v, Secret %v, want credential_invalid and no Secret", h.vaultErr(), h.secret(t))
	}
}

// The refresher reads the credential as the cluster has it at each refresh. A rotated credential gets a client of its
// own, and the runs write from its vault.
func TestRefresh_MakesANewClientWhenTheCredentialChanges(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	for range 2 {
		h.refresh(t)
	}
	rotated := credential()
	rotated.Data[credentialSecretKey] = []byte(strings.Replace(credentialJSON, sentinel, "rotated", 1))
	if err := h.k8s.Update(t.Context(), rotated); err != nil {
		t.Fatal(err)
	}
	h.vault.SetSecret("some-app--ApiKey", "from the new credential's vault")

	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	if h.clients != 2 {
		t.Errorf("made %d clients, want 2", h.clients)
	}
	assertFile(t, h.secret(t), `{"ApiKey":"from the new credential's vault"}`)
}

func TestReconcile_LeavesASecretThatIsNotItsOwn(t *testing.T) {
	release := helmRelease(t, "")
	other := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{Name: appSecretsName, Namespace: namespace},
		Data:       map[string][]byte{"other": []byte("data")},
	}
	h := newHarness(t, credential(), release, other)

	h.refresh(t)
	err := h.reconcile(t, release)

	// Tried again, since the other Secret's deletion starts no run.
	if errors.Is(err, reconcile.TerminalError(nil)) || errorType(err) != "secret_not_owned" {
		t.Errorf("error = %v, want secret_not_owned, tried again", err)
	}
	if got := h.secret(t).Data; string(got["other"]) != "data" || len(got) != 1 {
		t.Errorf("the Secret changed: %v", got)
	}
}

// A file larger than a Secret holds is not tried again: only a change in the vault, which runs the app again, or a
// deploy fixes it.
func TestReconcile_WritesNoSecretWhenTheFileIsTooLarge(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--Large", strings.Repeat("x", maxSecretSize))

	h.refresh(t)
	err := h.reconcile(t, release)

	if errorType(err) != "too_large" || !errors.Is(err, reconcile.TerminalError(nil)) || h.secret(t) != nil {
		t.Errorf("error = %v, want a terminal too_large, and no Secret", err)
	}
}

func TestReconcile_RefusesADeploymentItCannotRead(t *testing.T) {
	release := helmRelease(t, "")
	release.Annotations[apprelease.AppReleaseDeploymentAnnotation] = `{"apiVersion":"resources.altinn.studio/v2","kind":"AppReleaseDeployment"}`
	h := newHarness(t, credential(), release)

	h.refresh(t)
	err := h.reconcile(t, release)

	if !errors.Is(err, reconcile.TerminalError(nil)) || errorType(err) != errorDeploymentUnreadable {
		t.Errorf("error = %v, want a terminal app_release_deployment_unreadable", err)
	}
	if h.secret(t) != nil || h.state(release) != stateWaiting {
		t.Errorf("want no Secret and the app waiting, got state %q", h.state(release))
	}
}

func TestReconcile_DeletesTheSecretOnceAReleaseWithoutARuntimeVersionIsReady(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.refresh(t)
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
// A refresh that could not queue the apps queues them at the next refresh, though the vault did not change since.
func TestRefresh_QueuesTheAppsAgainWhenQueueingFailed(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	k8s, ok := h.k8s.(client.WithWatch)
	if !ok {
		t.Fatal("the harness's client cannot be intercepted")
	}
	failed := false
	h.reconciler.refresher.k8sClient = interceptor.NewClient(k8s, interceptor.Funcs{
		List: func(ctx context.Context, c client.WithWatch, list client.ObjectList, opts ...client.ListOption) error {
			if !failed {
				failed = true
				return apierrors.NewServiceUnavailable("the API server is not ready")
			}
			return c.List(ctx, list, opts...)
		},
	})

	h.refresh(t)
	if len(h.reconciler.refresher.events) != 0 {
		t.Fatal("queued apps, though listing the HelmReleases failed")
	}
	h.refresh(t)

	if got := len(h.reconciler.refresher.events); got != 1 {
		t.Errorf("queued %d apps at the next refresh, want 1", got)
	}
}

// The refresher refreshes when it starts, and then every poll interval, until it stops.
func TestRefresher_RefreshesAtOnceAndEveryPollInterval(t *testing.T) {
	h := newHarness(t, credential())
	ctx, cancel := context.WithCancel(t.Context())
	stopped := make(chan error, 1)
	go func() { stopped <- h.reconciler.refresher.Start(ctx) }()
	waitFor := func(lists int) {
		t.Helper()
		for deadline := time.Now().Add(10 * time.Second); h.vault.Lists() < lists; time.Sleep(time.Millisecond) {
			if time.Now().After(deadline) {
				t.Fatalf("listed the vault %d times, want %d", h.vault.Lists(), lists)
			}
		}
	}

	waitFor(1)
	h.clock.Advance(h.reconciler.refresher.pollInterval())
	waitFor(2)
	cancel()

	if err := <-stopped; err != nil {
		t.Errorf("Start = %v, want nil once stopped", err)
	}
}

// The refresher, the runs and the metrics share nothing a lock guards. Run with the race detector, this test makes
// them meet.
func TestRefresher_RunsBesideTheRunsAndTheMetrics(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	done := make(chan struct{})
	go func() {
		defer close(done)
		for i := range 20 {
			h.vault.SetSecret("some-app--ApiKey", strconv.Itoa(i))
			h.reconciler.refresher.refresh(t.Context())
		}
	}()
	for range 20 {
		if err := h.reconcile(t, release); err != nil {
			t.Error(err)
		}
		for _, count := range h.reconciler.apps.counts {
			_ = count.Load()
		}
		if state := h.reconciler.refresher.latest.Load(); state != nil {
			_ = state.lastListed
		}
	}
	<-done
}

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
			release := helmRelease(t, "")
			h := newHarness(t, credential(), release)
			h.vault.SetSecret("some-app--ApiKey", "first")
			h.refresh(t)
			if err := h.reconcile(t, release); err != nil {
				t.Fatal(err)
			}
			h.vault.SetSecret("some-app--ApiKey", "second")
			h.refresh(t)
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
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.vault.SetSecret("some-app--ApiKey", "first")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	h.vault.SetSecret("some-app--ApiKey", "second")
	h.refresh(t)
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
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.refresh(t)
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
	moved := helmRelease(t, "")
	other := helmReleaseOf(t, "other-app", "", "v1")
	unowned := &corev1.Secret{ObjectMeta: metav1.ObjectMeta{
		Name: "apps-runtime-telemetry-env", Namespace: namespace, Labels: map[string]string{managedByLabel: managedBy},
	}}
	h := newHarness(t, credential(), moved, other, unowned)
	h.refresh(t)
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
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.refresh(t)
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
	release := helmRelease(t, "")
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

	h.refresh(t)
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
func TestRefresh_RefusesACredentialSecretWithoutItsKey(t *testing.T) {
	release := helmRelease(t, "")
	wrongKey := credential()
	wrongKey.Data = map[string][]byte{"appsettings.json": []byte(credentialJSON)}
	h := newHarness(t, wrongKey, release)

	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	if got := errorTypeOf(h.vaultErr()); got != "credential_invalid" {
		t.Errorf("refresh error = %v, want credential_invalid", h.vaultErr())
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
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.refresh(t)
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

// A run that writes nothing keeps the app's Secret, and the gauge counts the app as kept, not as waiting.
func TestReconcile_KeepsTheSecretOfADeploymentItCannotRead(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.refresh(t)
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
		h.reconciler.refresher.refresh(ctx)
		_, err := h.reconciler.Reconcile(ctx, reconcile.Request{NamespacedName: client.ObjectKeyFromObject(release)})
		errs = append(errs, err, h.vaultErr())
	}

	release := helmRelease(t, `"secrets":{"names":["Not-There"]}`)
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
