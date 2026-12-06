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
