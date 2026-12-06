package app

import (
	"os"
	"path/filepath"
	"reflect"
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

// Go reads only the parts of the contract it uses, and ignores keys it doesn't know. A key the files rename would leave
// its field empty everywhere, so each field must be set somewhere in the files. A field that is zero in some places,
// such as optional, is still set in others.
func TestEveryFieldOfTheContractIsSetInTheFiles(t *testing.T) {
	fields := map[string]bool{}
	visit(reflect.ValueOf(load(t)), fields)
	if len(fields) == 0 {
		t.Fatal("the walk found no fields")
	}
	for field, set := range fields {
		if !set {
			t.Errorf("%s is empty everywhere in the contract files. Is its key renamed?", field)
		}
	}
}

// visit records each exported field of the structs it reaches, and whether any of them sets it.
func visit(value reflect.Value, fields map[string]bool) {
	kind := value.Kind()
	if kind == reflect.Pointer && !value.IsNil() {
		visit(value.Elem(), fields)
		return
	}
	if kind == reflect.Struct {
		for i := range value.NumField() {
			field := value.Type().Field(i)
			if !field.IsExported() {
				continue
			}
			name := value.Type().Name() + "." + field.Name
			fields[name] = fields[name] || !value.Field(i).IsZero()
			visit(value.Field(i), fields)
		}
		return
	}
	if kind == reflect.Slice || kind == reflect.Array {
		for i := range value.Len() {
			visit(value.Index(i), fields)
		}
		return
	}
	if kind == reflect.Map {
		for _, key := range value.MapKeys() {
			visit(value.MapIndex(key), fields)
		}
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
