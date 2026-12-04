package appcontract

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

const header = "apiVersion: altinn.studio/v1\nkind: App\n"

func TestParseAppAcceptsTheValidFixtures(t *testing.T) {
	for name, content := range fixtures(t, "valid") {
		t.Run(name, func(t *testing.T) {
			if _, err := ParseApp(content); err != nil {
				t.Fatal(err)
			}
		})
	}
}

func TestParseAppRejectsTheInvalidFixtures(t *testing.T) {
	for name, content := range fixtures(t, "invalid") {
		t.Run(name, func(t *testing.T) {
			_, err := ParseApp(content)
			if _, ok := errors.AsType[*InvalidAppError](err); !ok {
				t.Fatalf("got %v, want an InvalidAppError", err)
			}
		})
	}
}

func TestParseAppNamesTheEnvironmentWhereMinIsAboveMax(t *testing.T) {
	_, err := ParseApp(fixture(t, "invalid", "min-above-max.yaml"))
	want := "/spec/environments/tt02/scaling/autoscaling: min is 4, which is more than max, 2."
	if err == nil || !strings.Contains(err.Error(), want) {
		t.Fatalf("got %v, want %q", err, want)
	}
}

func TestParseAppReadsTheFields(t *testing.T) {
	app, err := ParseApp([]byte(header + `spec:
  runtimeVersion: 9
  resources:
    requests: { cpu: 0.5, memory: 512Mi }
  secrets: { all: true }
`))
	if err != nil {
		t.Fatal(err)
	}
	if app.Spec.RuntimeVersion == nil || *app.Spec.RuntimeVersion != 9 {
		t.Errorf("runtimeVersion = %v, want 9", app.Spec.RuntimeVersion)
	}
	if got := app.Spec.Resources.Requests.CPU; got != "0.5" {
		t.Errorf("cpu = %q, want 0.5", got)
	}
	if app.Spec.Secrets.All == nil || !*app.Spec.Secrets.All {
		t.Error("secrets.all is not true")
	}
}

func TestForEnvironmentReplacesAFieldAsAWhole(t *testing.T) {
	app, err := ParseApp(fixture(t, "valid", "environments.yaml"))
	if err != nil {
		t.Fatal(err)
	}

	production := app.Spec.ForEnvironment("production")
	if production.Scaling.Replicas == nil || *production.Scaling.Replicas != 3 ||
		production.Scaling.Autoscaling != nil {
		t.Errorf("production scaling = %+v, want 3 fixed replicas", production.Scaling)
	}
	tt02 := app.Spec.ForEnvironment("tt02")
	if tt02.Scaling.Autoscaling.Max != 2 || tt02.Resources == nil {
		t.Errorf("tt02 = %+v, want its own scaling and resources", tt02)
	}
	if at22 := app.Spec.ForEnvironment("at22"); at22.Scaling.Autoscaling.Max != 10 || at22.Resources != nil {
		t.Errorf("at22 = %+v, want the shared fields", at22)
	}
}

func fixtures(t *testing.T, kind string) map[string][]byte {
	t.Helper()
	paths, err := filepath.Glob(filepath.Join("testdata", "app-yaml", kind, "*.yaml"))
	if err != nil || len(paths) == 0 {
		t.Fatalf("no %s fixtures: %v", kind, err)
	}
	files := make(map[string][]byte, len(paths))
	for _, path := range paths {
		files[filepath.Base(path)] = fixture(t, kind, filepath.Base(path))
	}
	return files
}

func fixture(t *testing.T, kind, name string) []byte {
	t.Helper()
	content, err := os.ReadFile(filepath.Join("testdata", "app-yaml", kind, name))
	if err != nil {
		t.Fatal(err)
	}
	return content
}
