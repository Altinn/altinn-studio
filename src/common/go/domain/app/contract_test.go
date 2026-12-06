package app

import (
	"os"
	"path/filepath"
	"testing"
)

// The contract files, which a host loads and passes in.
const contractDirectory = "../../../app-contract"

func TestParseContractReadsTheContract(t *testing.T) {
	contract := load(t)

	if contract.ImageLabels.RuntimeVersion != "studio.altinn.app-runtime.version" ||
		contract.ImageLabels.FormsAppLibraryVersion != "studio.altinn.forms-app.library.version" ||
		contract.ImageLabels.AppSpec != "studio.altinn.app.spec" {
		t.Errorf("the image labels are %+v", contract.ImageLabels)
	}
	for _, formsApp := range contract.FormsApp.RuntimeVersions {
		if _, ok := contract.RuntimeVersion(formsApp.RuntimeVersion); !ok {
			t.Errorf(
				"Altinn.App %s implies runtime version %d, which has no file",
				formsApp.LibraryVersions.From,
				formsApp.RuntimeVersion,
			)
		}
	}
}

func TestParseContractReadsRuntimeVersionNine(t *testing.T) {
	nine, ok := load(t).RuntimeVersion(9)
	if !ok {
		t.Fatal("runtime version 9 is missing")
	}

	if nine.Pod.Port != 5005 || nine.Pod.Probes.Readiness == "" {
		t.Errorf("the pod is %+v", nine.Pod)
	}
	if nine.RuntimeDirectory.ProvisionedSecrets.Name != "provisioned-secrets" {
		t.Errorf("the runtime directory is %+v", nine.RuntimeDirectory)
	}
	for _, value := range nine.StartupValues {
		if value.Name == "" || !value.Deployed.isOne() {
			t.Errorf("startup value %q does not have one source in a deploy: %+v", value.Name, value.Deployed)
		}
	}
}

func TestRuntimeVersionSaysWhenItDoesNotKnowAVersion(t *testing.T) {
	if _, ok := load(t).RuntimeVersion(10); ok {
		t.Error("runtime version 10 is not in the contract yet")
	}
}

func (v ValueSource) isOne() bool {
	set := 0
	for _, isSet := range []bool{
		v.Value != nil, v.ByEnvironment != nil, v.Format != nil, v.FieldRef != nil, v.Attributes != nil,
	} {
		if isSet {
			set++
		}
	}
	return set == 1
}

func TestParseContractRefusesAFileNotNamedForARuntimeVersion(t *testing.T) {
	_, err := ParseContract([]byte("{}"), map[string][]byte{"v9.json": []byte("{}")})
	if err == nil {
		t.Error("ParseContract reads v9.json")
	}
}

func load(t *testing.T) Contract {
	t.Helper()
	contract, err := os.ReadFile(filepath.Join(contractDirectory, "app-contract.json"))
	if err != nil {
		t.Fatal(err)
	}
	files, err := filepath.Glob(filepath.Join(contractDirectory, "runtime-versions", "*.json"))
	if err != nil {
		t.Fatal(err)
	}
	runtimeVersions := map[string][]byte{}
	for _, file := range files {
		content, readErr := os.ReadFile(file)
		if readErr != nil {
			t.Fatal(readErr)
		}
		runtimeVersions[filepath.Base(file)] = content
	}
	parsed, err := ParseContract(contract, runtimeVersions)
	if err != nil {
		t.Fatal(err)
	}
	return parsed
}
