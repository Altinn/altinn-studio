package apprelease

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// The contract's examples of deployment/app.yaml, which every reader of the file tests against.
const testdata = "../../../../common/app-contract/testdata/app-yaml"

func loadContract(t *testing.T) *Contract {
	t.Helper()
	contract, err := LoadContract("../../../../common/app-contract")
	if err != nil {
		t.Fatal(err)
	}
	return contract
}

func TestParseAppFile(t *testing.T) {
	contract := loadContract(t)
	for _, kind := range []string{"valid", "invalid"} {
		files, err := filepath.Glob(filepath.Join(testdata, kind, "*.yaml"))
		if err != nil || len(files) == 0 {
			t.Fatalf("no %s examples in %s", kind, testdata)
		}
		for _, file := range files {
			t.Run(kind+"/"+strings.TrimSuffix(filepath.Base(file), ".yaml"), func(t *testing.T) {
				data, err := os.ReadFile(file)
				if err != nil {
					t.Fatal(err)
				}
				_, err = contract.ParseAppFile(data)
				if kind == "valid" && err != nil {
					t.Fatalf("rejected: %v", err)
				}
				if kind == "invalid" && err == nil {
					t.Fatal("accepted")
				}
			})
		}
	}
}

func TestForEnvironmentReplacesWholeFields(t *testing.T) {
	contract := loadContract(t)
	file, err := contract.ParseAppFile([]byte(`
apiVersion: altinn.studio/v1
kind: App
spec:
  scaling:
    autoscaling: {min: 2, max: 10}
  resources:
    requests: {cpu: 100m, memory: 512Mi}
  environments:
    tt02:
      scaling:
        replicas: 1
      resources:
        requests: {cpu: 0.5}
`))
	if err != nil {
		t.Fatal(err)
	}

	tt02 := file.Spec.ForEnvironment("tt02")
	if tt02.Scaling.Autoscaling != nil || *tt02.Scaling.Replicas != 1 {
		t.Errorf("tt02 scaling: %+v", tt02.Scaling)
	}
	if tt02.Resources.Requests.CPU != "0.5" || tt02.Resources.Requests.Memory != "" {
		t.Errorf("tt02 does not replace resources as a whole: %+v", tt02.Resources.Requests)
	}

	production := file.Spec.ForEnvironment("production")
	if production.Scaling.Autoscaling.Max != 10 || production.Resources.Requests.Memory != "512Mi" {
		t.Errorf("production does not get the fields for every environment: %+v", production)
	}
}
