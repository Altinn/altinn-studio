package deploy

import (
	"os"
	"path/filepath"
	"testing"
)

func loadPipeline(t *testing.T) *Pipeline {
	t.Helper()
	root, err := RepositoryRoot()
	if err != nil {
		t.Fatal(err)
	}
	pipeline, err := LoadPipeline(filepath.Join(root, "src/App/azure-pipelines/deploy-app.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	return pipeline
}

// The merge step logs malformed shared values and goes on, so a deploy publishes a HelmRelease without them. The
// steps run as Bash@3 runs them, without -e.
func TestMalformedValuesDoNotFailTheBuild(t *testing.T) {
	dir := t.TempDir()
	if err := os.MkdirAll(filepath.Join(dir, "deployment"), 0o750); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "deployment", "values.yaml"), []byte("replicaCount: ["), 0o600); err != nil {
		t.Fatal(err)
	}
	helmRelease, err := loadPipeline(t).BuildHelmRelease(App{Dir: dir, Org: "ttd", Name: "malformed", Environment: "tt02"})
	if err != nil {
		t.Fatal(err)
	}
	spec, _ := helmRelease["spec"].(map[string]any)
	if spec["releaseName"] != "ttd-malformed" {
		t.Errorf("releaseName is %v", spec["releaseName"])
	}
}

// A step the harness skips must be one the deploy skips: with the merge step's condition false, the values are empty.
func TestSkippedStepLeavesItsOutputOut(t *testing.T) {
	pipeline := loadPipeline(t)
	pipeline.step(Steps[len(Steps)-1]).Condition = "eq('yes', 'no')"
	root, _ := RepositoryRoot()
	helmRelease, err := pipeline.BuildHelmRelease(App{
		Dir: filepath.Join(root, "charts/app/test/fixtures/template"), Org: "ttd", Name: "template-app", Environment: "tt02",
	})
	if err != nil {
		t.Fatal(err)
	}
	spec, _ := helmRelease["spec"].(map[string]any)
	if values, _ := spec["values"].(map[string]any); len(values) != 0 {
		t.Errorf("values with the merge step skipped: %v", values)
	}
}

// A release refuses deployment/templates, which the chart does not render, unless it is one of staf's releases
// without a runtime version, whose IngressRoute template the deploy uses.
func TestTemplatesAreRefusedButStafsWithoutARuntimeVersion(t *testing.T) {
	step := loadPipeline(t).step("Fail if unsupported templates directory exists")
	if step == nil {
		t.Fatal("deploy-app.yaml has no step that refuses templates")
	}
	dir := t.TempDir()
	templates := filepath.Join(dir, "app-commit", "deployment", "templates")
	if err := os.MkdirAll(templates, 0o750); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(templates, "ingress.yaml"), []byte("kind: IngressRoute\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	for _, release := range []struct {
		owner, runtimeVersion string
		refused               bool
	}{
		{"staf", "", false},
		{"staf", "9", true},
		{"ttd", "", true},
		{"ttd", "9", true},
	} {
		env := map[string]string{
			"APP_OWNER": release.owner, "RUNTIME_VERSION": release.runtimeVersion,
			"APP_COMMIT_ID": "app-commit", "PUSH_APPS_OCI_IMAGE": "true",
		}
		holds, err := ConditionHolds(step.Condition, env)
		if err != nil {
			t.Fatal(err)
		}
		refused := false
		if holds {
			_, err := step.run(dir, env)
			refused = err != nil
		}
		if refused != release.refused {
			t.Errorf("%s, runtime version %q: refused %v, want %v", release.owner, release.runtimeVersion, refused,
				release.refused)
		}
	}
}
