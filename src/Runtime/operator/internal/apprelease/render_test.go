package apprelease

import (
	"os"
	"path/filepath"
	"reflect"
	"testing"

	appcontract "altinn.studio/app-contract"
)

// The annotation is enough to render the app again: a HelmRelease rendered from the App spec read back from it is the
// same. Rendering that depends on anything else fails here.
func TestRenderAgainFromAnnotation(t *testing.T) {
	files, err := filepath.Glob("../../../../common/app-contract/testdata/app-yaml/valid/*.yaml")
	if err != nil || len(files) == 0 {
		t.Fatalf("no examples of deployment/app.yaml: %v", err)
	}
	cases := map[string]*appcontract.App{"no app.yaml": nil}
	for _, file := range files {
		data, err := os.ReadFile(file)
		if err != nil {
			t.Fatal(err)
		}
		app, err := appcontract.ParseApp(data)
		if err != nil {
			t.Fatalf("%s: %v", file, err)
		}
		cases[filepath.Base(file)] = &app
	}

	for name, file := range cases {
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
					RuntimeVersion:   9,
					AltinnAppVersion: "9.0.0",
					File:             file,
				}
				first, err := Render(spec, "key")
				if err != nil {
					t.Fatal(err)
				}
				read, err := ReadAppSpec(first)
				if err != nil {
					t.Fatal(err)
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
