package appsecretsync

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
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
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	k8sruntime "k8s.io/apimachinery/pkg/runtime"
	"k8s.io/apimachinery/pkg/types"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/client/fake"
	"sigs.k8s.io/controller-runtime/pkg/client/interceptor"
	"sigs.k8s.io/controller-runtime/pkg/event"
	"sigs.k8s.io/controller-runtime/pkg/log"
	"sigs.k8s.io/controller-runtime/pkg/reconcile"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/environment"
	"altinn.studio/common/domain/serviceowner"

	"altinn.studio/operator/internal"
	"altinn.studio/operator/internal/apprelease"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/fakes"
	"altinn.studio/operator/internal/operatorcontext"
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
	k8s        client.WithWatch
	azure      *fakes.Azure
}

func newHarness(t *testing.T, objects ...client.Object) *harness {
	t.Helper()
	scheme := k8sruntime.NewScheme()
	for _, add := range []func(*k8sruntime.Scheme) error{corev1.AddToScheme, helmv2.AddToScheme} {
		if err := add(scheme); err != nil {
			t.Fatal(err)
		}
	}
	k8s := fake.NewClientBuilder().WithScheme(scheme).WithObjects(objects...).Build()
	runtime, err := internal.NewRuntime(t.Context(),
		internal.WithClock(opclock.NewFakeClock()),
		internal.WithOperatorContext(&operatorcontext.Context{Environment: operatorcontext.EnvironmentLocal}),
	)
	if err != nil {
		t.Fatal(err)
	}
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	azure := fakes.NewAzure(t, "tenant", "client", sentinel)
	return &harness{
		reconciler: NewReconciler(runtime, k8s, k8s, contract, azure.Transport),
		k8s:        k8s,
		azure:      azure,
	}
}

func credential() *corev1.Secret {
	return &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{Name: credentialSecretName, Namespace: namespace},
		Data:       map[string][]byte{credentialSecretKey: []byte(credentialJSON)},
	}
}

func helmRelease(t *testing.T, secrets string) *helmv2.HelmRelease {
	t.Helper()
	return helmReleaseOf(t, "some-app", secrets)
}

// helmReleaseOf renders the HelmRelease of ttd's app on runtime version 9, with the app spec's secrets setting.
func helmReleaseOf(t *testing.T, appName, secrets string) *helmv2.HelmRelease {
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
		Image:             apprelease.Image{Repository: "registry/ttd-" + appName, Tag: "v1"},
		Commit:            "commit",
		Deploy:            apprelease.Deploy{DeploymentID: "1", BuildID: "2"},
	}, "")
	if err != nil {
		t.Fatal(err)
	}
	release.UID = types.UID("helmrelease-uid-" + appName)
	return release
}

// refresh lists the vault as the refresher does every poll interval.
func (h *harness) refresh(t *testing.T) {
	t.Helper()
	h.reconciler.refresher.refresh(t.Context())
}

// vaultErr is why the latest refresh has no listing.
func (h *harness) vaultErr() error {
	return h.reconciler.refresher.latest.Load().err
}

func (h *harness) reconcile(t *testing.T, release *helmv2.HelmRelease) error {
	t.Helper()
	request := reconcile.Request{NamespacedName: client.ObjectKeyFromObject(release)}
	_, err := h.reconciler.Reconcile(t.Context(), request)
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

// intercept puts funcs between the runs and the API server.
func (h *harness) intercept(funcs interceptor.Funcs) {
	h.reconciler.k8sClient = interceptor.NewClient(h.k8s, funcs)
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

func errorTypeOf(err error) string {
	if err == nil {
		return ""
	}
	return errorType(err)
}

func TestReconcile_WritesTheSecretOfANewApp(t *testing.T) {
	release := helmRelease(t, `"secrets":{"names":["Shared-ApiKey","Not-There"]}`)
	h := newHarness(t, credential(), release)
	h.azure.Vault.SetSecret("some-app--ApiKey", "own")
	h.azure.Vault.SetSecret("Shared-ApiKey", "shared")
	h.azure.Vault.SetSecret("Unlisted", "unlisted")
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
}

func TestReconcile_UpdatesTheSecretWhenTheVaultChanges(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.azure.Vault.SetSecret("some-app--ApiKey", "first")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	h.azure.Vault.SetSecret("some-app--ApiKey", "second")
	h.azure.Vault.SetSecret("some-app--Other", "other")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	assertFile(t, h.secret(t), `{"ApiKey":"second","Other":"other"}`)
}

// After every listing the refresher runs every v9 app, and a run writes only what changed. After a failed listing it
// runs none, since they keep what they have.
func TestRefresh_RunsEveryAppAfterEachListing(t *testing.T) {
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
		want   []string
	}{
		{name: "a listing", change: func() {}, want: []string{v9.Name}},
		{name: "a failed listing", change: func() { h.azure.Vault.SetListError(0, fakes.ForbiddenError()) }},
		{name: "a listing again", change: func() { h.azure.Vault.SetListError(0, nil) }, want: []string{v9.Name}},
	} {
		step.change()
		h.refresh(t)
		if got := queued(); !slices.Equal(got, step.want) {
			t.Errorf("%s: queued %v, want %v", step.name, got, step.want)
		}
	}
}

// A cluster without v9 apps has no listing: the refresher neither calls the vault nor keeps its values.
func TestRefresh_ListsTheVaultOnlyWithV9Apps(t *testing.T) {
	h := newHarness(t, credential())
	h.refresh(t)
	if h.azure.Vault.Lists() != 0 || h.reconciler.refresher.latest.Load() != nil {
		t.Fatal("listed the vault in a cluster without v9 apps")
	}

	release := helmRelease(t, "")
	if err := h.k8s.Create(t.Context(), release); err != nil {
		t.Fatal(err)
	}
	h.refresh(t)
	if h.azure.Vault.Lists() != 1 || h.reconciler.refresher.latest.Load() == nil {
		t.Fatal("did not list the vault for the cluster's v9 app")
	}

	if err := h.k8s.Delete(t.Context(), release); err != nil {
		t.Fatal(err)
	}
	h.refresh(t)
	if h.reconciler.refresher.latest.Load() != nil || h.reconciler.refresher.vault != nil {
		t.Error("kept the listing after the last v9 app went")
	}
}

// A new app's run asks the refresher for a listing now, and an app that has its Secret does not.
func TestReconcile_NudgesTheRefresherForANewApp(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.refresh(t)

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	if len(h.reconciler.refresher.nudges) != 1 {
		t.Fatal("a new app did not nudge the refresher")
	}
	<-h.reconciler.refresher.nudges

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	if len(h.reconciler.refresher.nudges) != 0 {
		t.Error("an app that has its Secret nudged the refresher")
	}
}

// A v9 release's creation and changes to its spec or annotations run it. A status change, a v8 release and a release in
// another namespace do not.
func TestReleaseChanges_RunOnWhatARunReads(t *testing.T) {
	v9 := helmRelease(t, "")
	v9.Generation, v9.ResourceVersion = 1, "1"

	specChanged := v9.DeepCopy()
	specChanged.Generation = 2
	annotationChanged := v9.DeepCopy()
	annotationChanged.Annotations["altinn.studio/other"] = "changed"
	statusChanged := v9.DeepCopy()
	statusChanged.ResourceVersion = "2"
	statusChanged.Status.LastAttemptedRevision = "changed"

	v8 := v9.DeepCopy()
	delete(v8.Annotations, apprelease.AppReleaseDeploymentAnnotation)
	v8Changed := v8.DeepCopy()
	v8Changed.Generation = 2
	elsewhere := v9.DeepCopy()
	elsewhere.Namespace = "other"

	cases := []struct {
		name string
		runs bool
		got  bool
	}{
		{"a v9 release is created", true, releaseChanges.Create(event.CreateEvent{Object: v9})},
		{"a v9 release's spec changes", true,
			releaseChanges.Update(event.UpdateEvent{ObjectOld: v9, ObjectNew: specChanged})},
		{"a v9 release's annotations change", true,
			releaseChanges.Update(event.UpdateEvent{ObjectOld: v9, ObjectNew: annotationChanged})},
		{"a v8 release moves to v9", true,
			releaseChanges.Update(event.UpdateEvent{ObjectOld: v8, ObjectNew: v9})},
		{"a v9 release's status changes", false,
			releaseChanges.Update(event.UpdateEvent{ObjectOld: v9, ObjectNew: statusChanged})},
		{"a v8 release is created", false, releaseChanges.Create(event.CreateEvent{Object: v8})},
		{"a v8 release's spec changes", false,
			releaseChanges.Update(event.UpdateEvent{ObjectOld: v8, ObjectNew: v8Changed})},
		{"a v9 release in another namespace is created", false,
			releaseChanges.Create(event.CreateEvent{Object: elsewhere})},
	}
	for _, c := range cases {
		if c.got != c.runs {
			t.Errorf("%s: runs %t, want %t", c.name, c.got, c.runs)
		}
	}
}

// The refresher refreshes when it starts and when nudged, without waiting for the poll interval.
func TestRefresher_RefreshesWhenNudged(t *testing.T) {
	h := newHarness(t, credential(), helmRelease(t, ""))
	ctx, cancel := context.WithCancel(t.Context())
	stopped := make(chan error, 1)
	go func() { stopped <- h.reconciler.refresher.Start(ctx) }()
	waitFor := func(lists int) {
		t.Helper()
		for deadline := time.Now().Add(10 * time.Second); h.azure.Vault.Lists() < lists; time.Sleep(time.Millisecond) {
			if time.Now().After(deadline) {
				t.Fatalf("listed the vault %d times, want %d", h.azure.Vault.Lists(), lists)
			}
		}
	}

	waitFor(1)
	h.reconciler.refresher.nudge()
	waitFor(2)
	cancel()

	if err := <-stopped; err != nil {
		t.Errorf("Start = %v, want nil once stopped", err)
	}
}

// When the vault fails, the runs write from its last listing and do not fail: the refresher reports why.
func TestReconcile_KeepsTheSecretWhenTheVaultFails(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.azure.Vault.SetSecret("some-app--ApiKey", "first")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	h.azure.Vault.SetSecret("some-app--ApiKey", "second")
	h.azure.Vault.SetListError(0, fakes.ForbiddenError())
	h.refresh(t)

	if err := h.reconcile(t, release); err != nil {
		t.Errorf("run error = %v, want none", err)
	}
	if got := errorTypeOf(h.vaultErr()); got != "vault_refused" {
		t.Errorf("refresh error = %v, want vault_refused", h.vaultErr())
	}
	assertFile(t, h.secret(t), `{"ApiKey":"first"}`)
}

// A new app deployed while the vault fails gets its Secret from the vault's last listing.
func TestReconcile_WritesANewAppFromTheLastListingWhileTheVaultFails(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.azure.Vault.SetSecret("some-app--ApiKey", "listed")
	h.refresh(t)
	h.azure.Vault.SetListError(0, fakes.ForbiddenError())
	h.refresh(t)

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	assertFile(t, h.secret(t), `{"ApiKey":"listed"}`)
}

// A new app gets no Secret while the operator has no listing of the cluster's credential, so that its pods wait, and
// the run never calls the vault.
func TestReconcile_WritesNoSecretOfANewAppWithoutAListing(t *testing.T) {
	for name, prepare := range map[string]func(*testing.T, *harness){
		"before the first listing": func(*testing.T, *harness) {},
		"after a failed listing": func(t *testing.T, h *harness) {
			t.Helper()
			h.azure.Vault.SetListError(0, fakes.ForbiddenError())
			h.refresh(t)
		},
		"after the credential changed to one the vault refuses": func(t *testing.T, h *harness) {
			t.Helper()
			h.refresh(t)
			refused := credential()
			refused.Data[credentialSecretKey] = []byte(strings.Replace(credentialJSON, sentinel, "wrong", 1))
			if err := h.k8s.Update(t.Context(), refused); err != nil {
				t.Fatal(err)
			}
			h.refresh(t)
		},
		"without a credential": func(t *testing.T, h *harness) {
			t.Helper()
			if err := h.k8s.Delete(t.Context(), credential()); err != nil {
				t.Fatal(err)
			}
			h.refresh(t)
		},
	} {
		t.Run(name, func(t *testing.T) {
			release := helmRelease(t, "")
			h := newHarness(t, credential(), release)
			h.azure.Vault.SetSecret("some-app--ApiKey", "value")
			prepare(t, h)
			lists := h.azure.Vault.Lists()

			if err := h.reconcile(t, release); err != nil {
				t.Errorf("error = %v, want none", err)
			}

			if h.secret(t) != nil {
				t.Error("a Secret was written, want none, so that the app's pods wait")
			}
			if h.azure.Vault.Lists() != lists {
				t.Error("the run listed the vault")
			}
		})
	}
}

// A credential the refresher cannot read fails the refresh, before it signs in.
func TestRefresh_RefusesACredentialItCannotRead(t *testing.T) {
	for name, data := range map[string]map[string][]byte{
		"without the client secret": {credentialSecretKey: []byte(`{"kvSetting":{"SecretUri":"https://ttd.vault.azure.net/"}}`)},
		"under another key":         {"appsettings.json": []byte(credentialJSON)},
	} {
		t.Run(name, func(t *testing.T) {
			broken := credential()
			broken.Data = data
			h := newHarness(t, broken, helmRelease(t, ""))

			h.refresh(t)

			if got := errorTypeOf(h.vaultErr()); got != "credential_invalid" {
				t.Errorf("refresh error = %v, want credential_invalid", h.vaultErr())
			}
			if h.azure.Server.TokenRequests() != 0 {
				t.Error("the refresher signed in")
			}
		})
	}
}

// The refresher reads the credential at each refresh, so a rotated one gets a client of its own.
func TestRefresh_MakesANewClientWhenTheCredentialChanges(t *testing.T) {
	release := helmRelease(t, "")
	h := newHarness(t, credential(), release)
	h.refresh(t)
	h.refresh(t)
	rotated := credential()
	rotated.Data[credentialSecretKey] = []byte(strings.Replace(credentialJSON, "https://ttd.", "https://rotated.", 1))
	if err := h.k8s.Update(t.Context(), rotated); err != nil {
		t.Fatal(err)
	}
	h.azure.Vault.SetSecret("some-app--ApiKey", "after the rotation")

	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	if got := h.azure.Server.TokenRequests(); got != 2 {
		t.Errorf("signed in %d times, want 2: once for each credential", got)
	}
	assertFile(t, h.secret(t), `{"ApiKey":"after the rotation"}`)
}

// A release on a runtime version newer than the operator's contract waits for a new operator, so its run is not tried
// again.
func TestReconcile_RefusesARuntimeVersionItDoesNotKnow(t *testing.T) {
	release := helmRelease(t, "")
	var document map[string]any
	annotation := []byte(release.Annotations[apprelease.AppReleaseDeploymentAnnotation])
	if err := json.Unmarshal(annotation, &document); err != nil {
		t.Fatal(err)
	}
	spec, ok := document["spec"].(map[string]any)
	if !ok {
		t.Fatal("the annotation has no spec")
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

	if !errors.Is(err, reconcile.TerminalError(nil)) || errorType(err) != "app_release_deployment_unreadable" {
		t.Errorf("error = %v, want a terminal app_release_deployment_unreadable", err)
	}
	if h.secret(t) != nil {
		t.Error("a Secret was written")
	}
}

// A Secret with the app's name that the operator did not write becomes the app's, and goes with its HelmRelease.
func TestReconcile_TakesOverASecretWithTheAppsName(t *testing.T) {
	release := helmRelease(t, "")
	other := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{Name: appSecretsName, Namespace: namespace},
		Data:       map[string][]byte{"other": []byte("data")},
	}
	h := newHarness(t, credential(), release, other)
	h.azure.Vault.SetSecret("some-app--ApiKey", "value")
	h.refresh(t)

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	secret := h.secret(t)
	assertFile(t, secret, `{"ApiKey":"value"}`)
	if !metav1.IsControlledBy(secret, release) {
		t.Errorf("owners = %v, want the HelmRelease", secret.OwnerReferences)
	}
}

// The settings of the app's database, which cnpgsync writes into the same Secret, stay. Anything else goes.
func TestReconcile_KeepsTheFilesAnotherWriterPutThere(t *testing.T) {
	release := helmRelease(t, "")
	existing := &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{Name: appSecretsName, Namespace: namespace},
		Data: map[string][]byte{
			fileName:          []byte(`{"ApiKey":"old"}`),
			"postgresql.json": []byte(`{"PostgreSQL":{"ConnectionString":"made-up"}}`),
			"other":           []byte("data"),
		},
	}
	h := newHarness(t, credential(), release, existing)
	h.azure.Vault.SetSecret("some-app--ApiKey", "new")
	h.refresh(t)

	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}

	secret := h.secret(t)
	assertFile(t, secret, `{"ApiKey":"new"}`)
	if got := string(secret.Data["postgresql.json"]); got != `{"PostgreSQL":{"ConnectionString":"made-up"}}` {
		t.Errorf("postgresql.json = %s, want the one cnpgsync wrote", got)
	}
	if _, ok := secret.Data["other"]; ok {
		t.Error("a file the contract does not list stayed")
	}
}

var errModified = errors.New("the object has been modified")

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
			h.azure.Vault.SetSecret("some-app--ApiKey", "first")
			h.refresh(t)
			if err := h.reconcile(t, release); err != nil {
				t.Fatal(err)
			}
			h.azure.Vault.SetSecret("some-app--ApiKey", "second")
			h.refresh(t)
			updates := 0
			h.intercept(interceptor.Funcs{
				Update: func(ctx context.Context, c client.WithWatch, obj client.Object, opts ...client.UpdateOption) error {
					updates++
					if updates <= tt.conflicts {
						return apierrors.NewConflict(corev1.Resource("secrets"), obj.GetName(), errModified)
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
	h.azure.Vault.SetSecret("some-app--ApiKey", "first")
	h.refresh(t)
	if err := h.reconcile(t, release); err != nil {
		t.Fatal(err)
	}
	h.azure.Vault.SetSecret("some-app--ApiKey", "second")
	h.refresh(t)
	h.intercept(interceptor.Funcs{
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

// The chart mounts <release>-deployment, cut to 63 characters, with -app-secrets after it. Helm takes release names of
// up to 53 characters.
func TestSecretName_IsTheChartsName(t *testing.T) {
	for release, want := range map[string]string{
		"ttd-some-app":          "ttd-some-app-deployment-app-secrets",
		strings.Repeat("a", 53): strings.Repeat("a", 53) + "-deploymen-app-secrets",
		strings.Repeat("a", 52): strings.Repeat("a", 52) + "-deployment-app-secrets",
	} {
		if got := SecretName(release); got != want {
			t.Errorf("SecretName(%q) = %q, want %q", release, got, want)
		}
	}
}

// TestValues_NeverReachLogsSpansOrErrors refreshes and runs through every outcome with a sentinel as a value in the
// vault and as the credential's client secret, and checks the logs, the spans and the errors.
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
	h.azure.Vault.SetSecret("some-app--ApiKey", sentinel)
	run(h, release)
	h.azure.Vault.SetSecret("some-app--ApiKey", sentinel+"2")
	h.azure.Vault.SetError("some-app--ApiKey", fakes.ForbiddenError())
	run(h, release)
	h.azure.Vault.SetListError(0, fakes.ForbiddenError())
	run(h, release)
	h.azure.Vault.SetListError(0, nil)
	h.azure.Vault.ClearError("some-app--ApiKey")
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
