package apprelease

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
)

// The annotation is enough to render the app again: a HelmRelease rendered from the App spec read back from it is the
// same. Rendering that depends on anything else fails here.
func TestRenderAgainFromAnnotation(t *testing.T) {
	// The app specs Designer records for the contract's examples of deployment/app.yaml.
	files, err := filepath.Glob("../../../../common/app-contract/testdata/app-yaml/valid/*.json")
	if err != nil || len(files) == 0 {
		t.Fatalf("no examples of the app spec: %v", err)
	}
	cases := map[string]json.RawMessage{}
	for _, file := range files {
		data, err := os.ReadFile(file)
		if err != nil {
			t.Fatal(err)
		}
		var compact bytes.Buffer
		if err := json.Compact(&compact, data); err != nil {
			t.Fatalf("%s: %v", file, err)
		}
		cases[filepath.Base(file)] = compact.Bytes()
	}

	for name, declared := range cases {
		for _, environment := range []string{"tt02", "production", "at22"} {
			t.Run(name+"/"+environment, func(t *testing.T) {
				spec := AppSpec{
					Org:               "ttd",
					App:               "some-app",
					Environment:       environment,
					StudioEnvironment: "prod",
					Image:             Image{Repository: "ttdaltinnregistry01.azurecr.io/ttd-some-app", Tag: "v1"},
					Deploy: Deploy{
						DeploymentID: "7",
						BuildID:      "8",
						Traceparent:  "00-10a70559e28baab53a656c63e8527b66-c800de00e6d2fbbd-01",
					},
					RuntimeVersion:         9,
					FormsAppLibraryVersion: "9.0.0",
					Declared:               declared,
				}
				first, err := Render(spec, "key")
				if err != nil {
					t.Fatal(err)
				}
				read, err := ReadAppSpec(first)
				if err != nil {
					t.Fatal(err)
				}
				if !bytes.Equal(read.Declared, declared) {
					t.Errorf("the annotation's app spec is %s, the image's %s", read.Declared, declared)
				}
				second, err := Render(read, "key")
				if err != nil {
					t.Fatal(err)
				}
				if !reflect.DeepEqual(first, second) {
					t.Errorf("rendering again from the annotation differs:\nfirst:  %+v\nsecond: %+v", first, second)
				}
			})
		}
	}
}

func TestReadAppSpecRejectsUnknownVersions(t *testing.T) {
	helmRelease, err := Render(AppSpec{
		Org: "ttd", App: "some-app", Environment: "tt02", StudioEnvironment: "prod",
		Image:          Image{Repository: "r", Tag: "v1"},
		Deploy:         Deploy{DeploymentID: "1", BuildID: "2"},
		RuntimeVersion: 9,
		Declared:       json.RawMessage(`{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}}`),
	}, "")
	if err != nil {
		t.Fatal(err)
	}
	helmRelease.Annotations[AppSpecAnnotation] = `{"apiVersion":"resources.altinn.studio/v99","kind":"App","spec":{}}`
	if _, err := ReadAppSpec(helmRelease); err == nil {
		t.Error("an unknown version is read")
	}
	delete(helmRelease.Annotations, AppSpecAnnotation)
	if _, err := ReadAppSpec(helmRelease); err == nil {
		t.Error("a HelmRelease without the annotation is read")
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
			helmRelease, err := Render(AppSpec{
				Org: "ttd", App: "some-app", Environment: "tt02", StudioEnvironment: "prod",
				Image:          Image{Repository: "r", Tag: "v1"},
				Deploy:         Deploy{DeploymentID: "1", BuildID: "2"},
				RuntimeVersion: 9,
				Declared: json.RawMessage(
					`{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":` + test.horizontal + `}}}`,
				),
			}, "")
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
