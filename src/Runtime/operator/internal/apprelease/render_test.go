package apprelease

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/environment"
	"altinn.studio/common/domain/serviceowner"
)

const (
	testdata = "../../../../common/app-contract/testdata"
	// emptySpec is the record of an app spec that asks for the runtime's defaults.
	emptySpec = `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}}`
)

func contract(t *testing.T) app.Contract {
	t.Helper()
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	return contract
}

// release reads the record of a forms app's release on runtime version 9 with the app spec record.
func release(t *testing.T, spec string) app.ReleaseOnRuntimeVersion {
	t.Helper()
	c := contract(t)
	return releaseFromLabels(t, map[string]string{
		c.ImageLabels.RuntimeVersion: "9", c.ImageLabels.FormsAppLibraryVersion: "9.0.0", c.ImageLabels.AppSpec: spec,
	})
}

func releaseFromLabels(t *testing.T, labels map[string]string) app.ReleaseOnRuntimeVersion {
	t.Helper()
	record, err := app.ReadReleaseRecord(labels, contract(t))
	if err != nil {
		t.Fatal(err)
	}
	onRuntimeVersion, ok := record.(app.ReleaseOnRuntimeVersion)
	if !ok {
		t.Fatalf("%v is not a release on a runtime version", labels)
	}
	return onRuntimeVersion
}

func deployment(in string) Deployment {
	return Deployment{
		Org: serviceowner.MustParse("ttd"), App: app.MustParseName("some-app"), Environment: environment.MustParse(in),
		StudioEnvironment: "prod",
		Image:             Image{Repository: "ttdaltinnregistry01.azurecr.io/ttd-some-app", Tag: "v1"},
		Commit:            "4b825dc642cb6eb9a060e54bf8d69288fbee4904",
		Deploy: Deploy{
			DeploymentID: "7", BuildID: "8", Traceparent: "00-10a70559e28baab53a656c63e8527b66-c800de00e6d2fbbd-01",
		},
	}
}

// A deploy names the environment as deployment/app.yaml does: the annotation refuses another name, and a deploy
// without an environment is refused.
func TestRenderRefusesAnotherEnvironmentName(t *testing.T) {
	without := deployment("tt02")
	without.Environment = environment.Runtime{}
	if _, err := Render(
		release(t, emptySpec),
		without,
		"",
	); err == nil ||
		!strings.Contains(err.Error(), "environment") {
		t.Errorf("a deployment without an environment is rendered: %v", err)
	}
	helmRelease, err := Render(release(t, emptySpec), deployment("production"), "")
	if err != nil {
		t.Fatal(err)
	}
	annotation := helmRelease.Annotations[AppReleaseDeploymentAnnotation]
	for _, refused := range []string{`"environment":"prod"`, `"environment":"Production"`} {
		helmRelease.Annotations[AppReleaseDeploymentAnnotation] = strings.Replace(
			annotation, `"environment":"production"`, refused, 1,
		)
		if _, err := ReadAppReleaseDeployment(helmRelease); err == nil {
			t.Errorf("the annotation with %s is read", refused)
		}
	}
}

// roundTripCases are label sets of releases on runtime version 9: those among the contract's records of releases, and
// one for each app spec Designer records for the contract's examples of deployment/app.yaml, a forms app's unless it
// sets the runtime setup.
func roundTripCases(t *testing.T, c app.Contract) map[string]map[string]string {
	t.Helper()
	cases := map[string]map[string]string{}
	records, err := filepath.Glob(testdata + "/release-record/valid/*/labels.json")
	if err != nil || len(records) == 0 {
		t.Fatalf("no records of releases: %v", err)
	}
	for _, file := range records {
		var labels map[string]string
		if unmarshalErr := json.Unmarshal(readFile(t, file), &labels); unmarshalErr != nil {
			t.Fatalf("%s: %v", file, unmarshalErr)
		}
		if labels[c.ImageLabels.RuntimeVersion] != "" {
			cases[filepath.Base(filepath.Dir(file))] = labels
		}
	}
	examples, err := filepath.Glob(testdata + "/app-yaml/valid/*.yaml")
	if err != nil || len(examples) == 0 {
		t.Fatalf("no examples of the app spec: %v", err)
	}
	for _, example := range examples {
		file := strings.TrimSuffix(example, ".yaml") + ".json"
		var compact bytes.Buffer
		if compactErr := json.Compact(&compact, readFile(t, file)); compactErr != nil {
			t.Fatalf("%s: %v", file, compactErr)
		}
		labels := map[string]string{c.ImageLabels.RuntimeVersion: "9", c.ImageLabels.AppSpec: compact.String()}
		spec, readErr := app.ReadRecord(compact.String())
		if readErr != nil {
			t.Fatalf("%s: %v", file, readErr)
		}
		if _, set := spec.RuntimeVersion(); !set {
			labels[c.ImageLabels.FormsAppLibraryVersion] = "9.0.0"
		}
		cases[filepath.Base(file)] = labels
	}
	return cases
}

func readFile(t *testing.T, file string) []byte {
	t.Helper()
	data, err := os.ReadFile(file)
	if err != nil {
		t.Fatal(err)
	}
	return data
}

// defaultPackaging is an image Studio built with its default Dockerfile.
var defaultPackaging = &app.DefaultPackaging{Base: app.BaseImage{
	Reference: "ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0.0-da2265c786",
	Line:      "9-11.0",
	Revision:  "20261209135312",
}}

// The annotation is enough to render the app again: a HelmRelease rendered from the release read back from it is
// the same. Rendering that depends on anything else fails here.
func TestRenderAgainFromAnnotation(t *testing.T) {
	c := contract(t)
	cases := roundTripCases(t, c)
	for name, labels := range cases {
		for _, in := range []string{"tt02", "production", "at22"} {
			for packaging, packaged := range map[string]*app.DefaultPackaging{"": nil, "/default": defaultPackaging} {
				t.Run(name+"/"+in+packaging, func(t *testing.T) {
					renderAgainFromAnnotation(t, c, labels, in, packaged)
				})
			}
		}
	}
}

func renderAgainFromAnnotation(
	t *testing.T,
	c app.Contract,
	labels map[string]string,
	in string,
	packaging *app.DefaultPackaging,
) {
	t.Helper()
	deployed := deployment(in)
	deployed.Image.DefaultPackaging = packaging
	first, err := Render(releaseFromLabels(t, labels), deployed, "key")
	if err != nil {
		t.Fatal(err)
	}
	isForEnvironment(t, first, in)
	read, err := ReadAppReleaseDeployment(first)
	if err != nil {
		t.Fatal(err)
	}
	if got := read.AppSpec.Record(); got != labels[c.ImageLabels.AppSpec] {
		t.Errorf("the annotation's app spec is %s, the image's %s", got, labels[c.ImageLabels.AppSpec])
	}
	again, err := read.Release(c)
	if err != nil {
		t.Fatal(err)
	}
	second, err := Render(again, read.Deployment, "key")
	if err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(first, second) {
		t.Errorf("rendering again from the annotation differs:\nfirst:  %+v\nsecond: %+v", first, second)
	}
}

// An image Studio built with its default Dockerfile gives the release its packaging and base image. Any other image
// gives the values they had before.
func TestRenderGivesTheDefaultPackagingOfTheImage(t *testing.T) {
	var values struct {
		Image map[string]json.RawMessage `json:"image"`
	}
	without, err := Render(release(t, emptySpec), deployment("tt02"), "")
	if err != nil {
		t.Fatal(err)
	}
	if err = json.Unmarshal(without.Spec.Values.Raw, &values); err != nil {
		t.Fatal(err)
	}
	if _, ok := values.Image["defaultPackaging"]; ok || len(values.Image) != 3 {
		t.Errorf("an image built otherwise gives the image values %s", without.Spec.Values.Raw)
	}
	if strings.Contains(without.Annotations[AppReleaseDeploymentAnnotation], "defaultPackaging") {
		t.Errorf(
			"an image built otherwise gives the annotation %s",
			without.Annotations[AppReleaseDeploymentAnnotation],
		)
	}

	packaged := deployment("tt02")
	packaged.Image.DefaultPackaging = defaultPackaging
	with, err := Render(release(t, emptySpec), packaged, "")
	if err != nil {
		t.Fatal(err)
	}
	values.Image = nil
	if err = json.Unmarshal(with.Spec.Values.Raw, &values); err != nil {
		t.Fatal(err)
	}
	want := `{"base":{"reference":"ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0.0-da2265c786",` +
		`"line":"9-11.0","revision":"20261209135312"}}`
	if got := string(values.Image["defaultPackaging"]); got != want {
		t.Errorf("the values' image.defaultPackaging is %s", got)
	}
}

// isForEnvironment fails the test unless the app gets the environment's name, and the gateway routes the app's path
// on the environment's host to it, before any route the app spec adds.
func isForEnvironment(t *testing.T, helmRelease *helmv2.HelmRelease, in string) {
	t.Helper()
	var values struct {
		App struct {
			Environment string `json:"environment"`
		} `json:"app"`
		IngressRoute struct {
			Routes []struct {
				Match string `json:"match"`
			} `json:"routes"`
		} `json:"ingressRoute"`
	}
	if err := json.Unmarshal(helmRelease.Spec.Values.Raw, &values); err != nil {
		t.Fatal(err)
	}
	if values.App.Environment != in {
		t.Errorf("the app's environment is %q", values.App.Environment)
	}
	host := map[string]string{"production": "altinn.no", "tt02": "tt02.altinn.no", "at22": "at22.altinn.cloud"}[in]
	want := fmt.Sprintf(
		"Host(`ttd.apps.%s`)&&PathPrefix(`/ttd/some-app/`)||Host(`ttd.apps.%[1]s`)&&Path(`/ttd/some-app`)", host,
	)
	if match := values.IngressRoute.Routes[0].Match; match != want && !strings.HasPrefix(match, want+"||") {
		t.Errorf("the route is %s", match)
	}
}

func TestReadAppReleaseDeploymentRejectsUnknownVersions(t *testing.T) {
	helmRelease, err := Render(release(t, emptySpec), deployment("tt02"), "")
	if err != nil {
		t.Fatal(err)
	}
	helmRelease.Annotations[AppReleaseDeploymentAnnotation] = `{"apiVersion":"resources.altinn.studio/v99","kind":"AppReleaseDeployment","spec":{}}`
	if _, err := ReadAppReleaseDeployment(helmRelease); err == nil {
		t.Error("an unknown version is read")
	}
	delete(helmRelease.Annotations, AppReleaseDeploymentAnnotation)
	if _, err := ReadAppReleaseDeployment(helmRelease); err == nil {
		t.Error("a HelmRelease without the annotation is read")
	}
}

// A reader gets the deployment Render checked: without its environment, the app would get the default settings of its
// app spec, not those of the environment it runs in.
func TestReadAppReleaseDeploymentRefusesAnIncompleteDeployment(t *testing.T) {
	helmRelease, err := Render(release(t, emptySpec), deployment("tt02"), "")
	if err != nil {
		t.Fatal(err)
	}
	annotation := helmRelease.Annotations[AppReleaseDeploymentAnnotation]
	without := strings.Replace(annotation, `"environment":"tt02",`, "", 1)
	if without == annotation {
		t.Fatalf("the annotation has no environment to remove: %s", annotation)
	}
	helmRelease.Annotations[AppReleaseDeploymentAnnotation] = without
	if _, err := ReadAppReleaseDeployment(helmRelease); err == nil || !strings.Contains(err.Error(), "environment") {
		t.Errorf("a deployment without its environment is read: %v", err)
	}
}

// A deploy names the commit the release was built from, and readers still take an annotation written without it.
func TestRenderNamesTheCommit(t *testing.T) {
	without := deployment("tt02")
	without.Commit = ""
	if _, err := Render(release(t, emptySpec), without, ""); err == nil || !strings.Contains(err.Error(), "commit") {
		t.Errorf("a deployment without a commit is rendered: %v", err)
	}
	helmRelease, err := Render(release(t, emptySpec), deployment("tt02"), "")
	if err != nil {
		t.Fatal(err)
	}
	var values struct {
		App map[string]string `json:"app"`
	}
	if err := json.Unmarshal(helmRelease.Spec.Values.Raw, &values); err != nil {
		t.Fatal(err)
	}
	want := map[string]string{
		"org": "ttd", "name": "some-app", "version": "v1", "environment": "tt02",
		"commit": "4b825dc642cb6eb9a060e54bf8d69288fbee4904",
	}
	if !reflect.DeepEqual(values.App, want) {
		t.Errorf("the app's values are %v", values.App)
	}
	annotation := helmRelease.Annotations[AppReleaseDeploymentAnnotation]
	old := strings.Replace(annotation, `"commit":"4b825dc642cb6eb9a060e54bf8d69288fbee4904",`, "", 1)
	if old == annotation {
		t.Fatalf("the annotation has no commit to remove: %s", annotation)
	}
	helmRelease.Annotations[AppReleaseDeploymentAnnotation] = old
	if _, err := ReadAppReleaseDeployment(helmRelease); err != nil {
		t.Errorf("an annotation without a commit is not read: %v", err)
	}
}

// The app's names are the model's, in a deploy and in the annotation: a name the model refuses is refused.
func TestRenderRefusesANameTheModelRefuses(t *testing.T) {
	without := deployment("tt02")
	without.App = app.Name{}
	if _, err := Render(release(t, emptySpec), without, ""); err == nil || !strings.Contains(err.Error(), "app") {
		t.Errorf("a deployment without an app is rendered: %v", err)
	}
	helmRelease, err := Render(release(t, emptySpec), deployment("tt02"), "")
	if err != nil {
		t.Fatal(err)
	}
	annotation := helmRelease.Annotations[AppReleaseDeploymentAnnotation]
	for old, refused := range map[string]string{`"org":"ttd"`: `"org":"t-td"`, `"app":"some-app"`: `"app":"datamodels"`} {
		helmRelease.Annotations[AppReleaseDeploymentAnnotation] = strings.Replace(annotation, old, refused, 1)
		if _, err := ReadAppReleaseDeployment(
			helmRelease,
		); err == nil ||
			helmRelease.Annotations[AppReleaseDeploymentAnnotation] == annotation {
			t.Errorf("the annotation with %s is read", refused)
		}
	}
}

// Each kind of horizontal scaling sets the chart's values for it, and only those.
func TestRenderHorizontalScaling(t *testing.T) {
	cases := map[string]struct {
		want       map[string]any
		horizontal string
	}{
		"single": {
			horizontal: `{"single":{}}`,
			want:       map[string]any{"singleInstance": true},
		},
		"no replicas": {
			horizontal: `{"fixed":{"replicas":0}}`,
			want:       map[string]any{"autoscaling": map[string]any{"enabled": false}, "replicaCount": float64(0)},
		},
		"autoscaling": {
			horizontal: `{"autoscaling":{"min":2,"max":4}}`,
			want: map[string]any{"autoscaling": map[string]any{
				"enabled": true, "replicas": map[string]any{"min": float64(2), "max": float64(4)},
			}},
		},
	}
	for name, test := range cases {
		t.Run(name, func(t *testing.T) {
			spec := `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":` +
				test.horizontal + `}}}`
			helmRelease, err := Render(release(t, spec), deployment("tt02"), "")
			if err != nil {
				t.Fatal(err)
			}
			var values map[string]any
			if err := json.Unmarshal(helmRelease.Spec.Values.Raw, &values); err != nil {
				t.Fatal(err)
			}
			got := map[string]any{}
			for _, key := range []string{"singleInstance", "autoscaling", "replicaCount"} {
				if value, ok := values[key]; ok {
					got[key] = value
				}
			}
			if !reflect.DeepEqual(got, test.want) {
				t.Errorf("values %v, want %v", got, test.want)
			}
		})
	}
}

// The app spec's requests and limits reach the chart as they are. A limit without a request removes the chart's default
// request, so Kubernetes takes the limit as the request instead of a default that could be above it.
func TestRenderVerticalScaling(t *testing.T) {
	cases := map[string]struct {
		want  map[string]any
		fixed string
	}{
		"requests and limits": {
			fixed: `{"requests":{"cpu":"250m","memory":"384Mi"},"limits":{"cpu":"1","memory":"1Gi"}}`,
			want: map[string]any{
				"requests": map[string]any{"cpu": "250m", "memory": "384Mi"},
				"limits":   map[string]any{"cpu": "1", "memory": "1Gi"},
			},
		},
		"a limit without a request": {
			fixed: `{"limits":{"memory":"128Mi"}}`,
			want: map[string]any{
				"requests": map[string]any{"memory": nil},
				"limits":   map[string]any{"memory": "128Mi"},
			},
		},
		"a request for another resource": {
			fixed: `{"requests":{"memory":"64Mi"},"limits":{"cpu":"500m"}}`,
			want: map[string]any{
				"requests": map[string]any{"memory": "64Mi", "cpu": nil},
				"limits":   map[string]any{"cpu": "500m"},
			},
		},
		"requests only": {
			fixed: `{"requests":{"cpu":"100m"}}`,
			want:  map[string]any{"requests": map[string]any{"cpu": "100m"}},
		},
	}
	for name, test := range cases {
		t.Run(name, func(t *testing.T) {
			spec := `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"vertical":{"fixed":` +
				test.fixed + `}}}}`
			helmRelease, err := Render(release(t, spec), deployment("tt02"), "")
			if err != nil {
				t.Fatal(err)
			}
			var values struct {
				Resources map[string]any `json:"resources"`
			}
			if err := json.Unmarshal(helmRelease.Spec.Values.Raw, &values); err != nil {
				t.Fatal(err)
			}
			if !reflect.DeepEqual(values.Resources, test.want) {
				t.Errorf("resources %v, want %v", values.Resources, test.want)
			}
		})
	}
}

// renderedValues renders the release with the app spec record in tt02, and returns the chart's values.
func renderedValues(t *testing.T, spec string) map[string]any {
	t.Helper()
	helmRelease, err := Render(release(t, spec), deployment("tt02"), "")
	if err != nil {
		t.Fatal(err)
	}
	var values map[string]any
	if err := json.Unmarshal(helmRelease.Spec.Values.Raw, &values); err != nil {
		t.Fatal(err)
	}
	return values
}

// The app's own route comes first. The spec's hosts are names in the environment's domain, and the app answers on
// each of them under its own path and under each path the spec adds.
func TestRenderRoutes(t *testing.T) {
	values := renderedValues(t, `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"routes":`+
		`{"hostNames":["example-owner"],"paths":["/api/"]}}}`)

	routes, _ := values["ingressRoute"].(map[string]any)["routes"].([]any)
	got := routes[0].(map[string]any)["match"]
	want := "Host(`ttd.apps.tt02.altinn.no`)&&PathPrefix(`/ttd/some-app/`)||" +
		"Host(`ttd.apps.tt02.altinn.no`)&&Path(`/ttd/some-app`)||" +
		"Host(`ttd.apps.tt02.altinn.no`)&&PathPrefix(`/api/`)||" +
		"Host(`ttd.apps.tt02.altinn.no`)&&Path(`/api`)||" +
		"Host(`example-owner.apps.tt02.altinn.no`)&&PathPrefix(`/ttd/some-app/`)||" +
		"Host(`example-owner.apps.tt02.altinn.no`)&&Path(`/ttd/some-app`)||" +
		"Host(`example-owner.apps.tt02.altinn.no`)&&PathPrefix(`/api/`)||" +
		"Host(`example-owner.apps.tt02.altinn.no`)&&Path(`/api`)"
	if got != want {
		t.Errorf("the route is %s", got)
	}
	if len(routes) != 1 {
		t.Errorf("%d routes, want the one with every rule", len(routes))
	}
}

// Each runtime setting of the app spec sets the chart's values for it, and an app spec without them sets none of
// them.
func TestRenderRuntimeSettings(t *testing.T) {
	keys := []string{"serviceAccount", "podLabels", "probes", "terminationGracePeriodSeconds"}
	cases := map[string]struct {
		want     map[string]any
		settings string
	}{
		"none": {settings: `{}`, want: map[string]any{}},
		"identity": {
			settings: `{"identity":{"azure":{"clientId":"0f8fad5b-d9cb-469f-a165-70867728950e"}}}`,
			want: map[string]any{
				"serviceAccount": map[string]any{"annotations": map[string]any{
					"azure.workload.identity/client-id": "0f8fad5b-d9cb-469f-a165-70867728950e",
				}},
				"podLabels": map[string]any{"azure.workload.identity/use": "true"},
			},
		},
		"health checks": {
			settings: `{"healthChecks":{"startup":{"intervalSeconds":10,"timeoutSeconds":5,"failures":30},` +
				`"liveness":{"failures":6}}}`,
			want: map[string]any{"probes": map[string]any{
				"startup": map[string]any{
					"periodSeconds": float64(10), "timeoutSeconds": float64(5), "failureThreshold": float64(30),
				},
				"liveness": map[string]any{"failureThreshold": float64(6)},
			}},
		},
		"shutdown": {
			settings: `{"shutdown":{"gracePeriodSeconds":300}}`,
			want:     map[string]any{"terminationGracePeriodSeconds": float64(300)},
		},
	}
	for name, test := range cases {
		t.Run(name, func(t *testing.T) {
			values := renderedValues(t, `{"apiVersion":"altinn.studio/v1","kind":"App","spec":`+test.settings+`}`)
			got := map[string]any{}
			for _, key := range keys {
				if value, ok := values[key]; ok {
					got[key] = value
				}
			}
			if !reflect.DeepEqual(got, test.want) {
				t.Errorf("values %v, want %v", got, test.want)
			}
		})
	}
}

// The connect timeout is a pod annotation of the network proxy, beside the deploy's.
func TestRenderNetwork(t *testing.T) {
	values := renderedValues(t, `{"apiVersion":"altinn.studio/v1","kind":"App","spec":`+
		`{"network":{"connectTimeoutSeconds":30}}}`)

	annotations, _ := values["podAnnotations"].(map[string]any)
	if got := annotations["config.linkerd.io/proxy-outbound-connect-timeout"]; got != "30s" {
		t.Errorf("the connect timeout is %v", got)
	}
	if annotations["altinn.studio/deployment-id"] != "7" {
		t.Errorf("the deploy's annotations are %v", annotations)
	}
}

// Autoscaling's memory target and pace reach the chart's autoscaling values. A direction keeps the chart's default for
// what the spec leaves out of it.
func TestRenderAutoscalingMemoryAndPace(t *testing.T) {
	values := renderedValues(t, `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":`+
		`{"autoscaling":{"min":2,"max":10,"memoryUtilization":80,`+
		`"scaleUp":{"rate":{"replicas":4,"periodSeconds":15}},"scaleDown":{"waitSeconds":120}}}}}}`)

	want := map[string]any{
		"enabled":              true,
		"replicas":             map[string]any{"min": float64(2), "max": float64(10)},
		"avgMemoryUtilization": float64(80),
		"behavior": map[string]any{
			"scaleUp": map[string]any{"policies": []any{
				map[string]any{"type": "Pods", "value": float64(4), "periodSeconds": float64(15)},
			}},
			"scaleDown": map[string]any{"stabilizationWindowSeconds": float64(120)},
		},
	}
	if got := values["autoscaling"]; !reflect.DeepEqual(got, want) {
		t.Errorf("autoscaling %v, want %v", got, want)
	}
}
