package app

import (
	"maps"
	"reflect"
	"slices"
	"strings"
	"testing"

	"altinn.studio/common/domain/environment"
)

const (
	validContract = `{
		"imageLabels": {
			"runtimeVersion": "a", "formsAppLibraryVersion": "b", "appSpec": "c",
			"formsAppPackaging": "d", "formsAppBaseImage": "e", "formsAppBaseImageLine": "f", "formsAppBaseImageRevision": "g"
		},
		"formsApp": {"runtimeVersions": [{"runtimeVersion": 9, "libraryVersions": {"from": "9.0.0", "before": "10.0.0"}}]}
	}`
	validSetup = `{
		"ports": [{"name": "http", "port": 5005}],
		"routes": [{"path": "/{org}/{app}/", "port": "http"}],
		"health": {
			"startup": {"port": "http", "path": "/health/startup"},
			"readiness": {"port": "http", "path": "/health/ready"},
			"liveness": {"port": "http", "path": "/health/live"}
		},
		"startupValues": [{"name": "A", "deployed": {"value": "x"}}],
		"runtimeDirectory": {
			"runtimeConfiguration": {"name": "runtime-config", "files": []},
			"appSecrets": {"name": "app-secrets", "files": []},
			"provisionedSecrets": {"name": "provisioned-secrets", "files": [{"name": "maskinporten.json"}]}
		},
		"runtimeConfiguration": {"A:B": {"required": "always", "appliesWhileRunning": false, "deployed": "common", "localRun": true}},
		"formsApp": {
			"features": {"eFormidling": {"onlyIn": ["production", "tt02"]}},
			"runtimeConfiguration": {
				"C:D": {"required": {"feature": "eFormidling"}, "appliesWhileRunning": true, "deployed": "environment", "localRun": false, "unavailableIn": ["at22"]},
				"E:F": {"required": "optional", "appliesWhileRunning": false, "localRun": true}
			}
		}
	}`
)

func TestParseContractReadsAValidContract(t *testing.T) {
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(validSetup)})
	if err != nil {
		t.Fatal(err)
	}
	if setup, ok := contract.Find(9); !ok || setup.Version != 9 {
		t.Errorf("Find(9) is %v, %v", setup.Version, ok)
	}
}

// An empty value sets the variable to nothing, which overrides one an image sets. The .NET model reads it too.
func TestParseContractReadsAnEmptyValue(t *testing.T) {
	setup := strings.Replace(validSetup, `{"value": "x"}`, `{"value": ""}`, 1)
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(setup)})
	if err != nil {
		t.Fatal(err)
	}
	nine, _ := contract.Find(9)
	if value := nine.StartupValues[0].Deployed.Value; value == nil || *value != "" {
		t.Errorf("the value is %v", value)
	}
}

func TestParseContractReadsTheRuntimeConfigurationAndFeatures(t *testing.T) {
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(validSetup)})
	if err != nil {
		t.Fatal(err)
	}
	setup, _ := contract.Find(9)
	want := map[string]ConfigurationKey{
		"A:B": {Required: KeyRequirement{Always: true}, Deployed: CommonConfiguration, LocalRun: true},
		"C:D": {
			Required: KeyRequirement{Feature: "eFormidling"}, Deployed: EnvironmentConfiguration,
			UnavailableIn: []environment.Runtime{environment.MustParse("at22")}, AppliesWhileRunning: true,
		},
		"E:F": {LocalRun: true},
	}
	got := map[string]ConfigurationKey{"A:B": setup.RuntimeConfiguration["A:B"]}
	maps.Copy(got, setup.FormsApp.RuntimeConfiguration)
	if !reflect.DeepEqual(got, want) || len(setup.RuntimeConfiguration) != 1 {
		t.Errorf("keys %+v, want %+v", got, want)
	}
	if onlyIn := setup.FormsApp.Features["eFormidling"].OnlyIn; !slices.Equal(
		onlyIn,
		[]environment.Runtime{environment.Production, environment.MustParse("tt02")},
	) {
		t.Errorf("eFormidling only in %v", onlyIn)
	}
}

func TestParseContractReadsTheStartupValuesOfALocalRun(t *testing.T) {
	setup := strings.Replace(validSetup, `{"name": "A", "deployed": {"value": "x"}}`, `
		{"name": "A", "deployed": {"value": "x"}, "localRun": {"studioctl": {"optional": false}}},
		{"name": "B", "deployed": {"value": "x"}, "localRun": {"format": "{app}"}},
		{"name": "C", "deployed": {"value": "x"}}`, 1)
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(setup)})
	if err != nil {
		t.Fatal(err)
	}
	values, _ := contract.Find(9)
	a, b, c := values.StartupValues[0].LocalRun, values.StartupValues[1].LocalRun, values.StartupValues[2].LocalRun
	if a == nil || a.Studioctl == nil || a.Studioctl.Optional {
		t.Errorf("A in a local run is %+v, want a required value studioctl chooses", a)
	}
	if b == nil || b.Format == nil || *b.Format != "{app}" {
		t.Errorf("B in a local run is %+v, want the format {app}", b)
	}
	if c != nil {
		t.Errorf("C in a local run is %+v, want none", c)
	}
}

// Go decides nothing from the library versions, so the order of the range is the .NET model's to check.
func TestParseContractLeavesTheOrderOfTheRangeToTheDotNetModel(t *testing.T) {
	contract := strings.Replace(validContract, `"before": "10.0.0"`, `"before": "8.11.0"`, 1)
	if _, err := ParseContract([]byte(contract), map[string][]byte{"9.json": []byte(validSetup)}); err != nil {
		t.Fatal(err)
	}
}

// The model reads only some of the contract, and leaves the rest to the .NET model.
func TestParseContractReadsEveryPlaceholderAndSkipsWhatItDoesNotRead(t *testing.T) {
	setup := strings.Replace(validSetup, `{"name": "A", "deployed": {"value": "x"}}`, `
		{"name": "A", "deployed": {"format": "{org}/{app} {appVersion}"}, "other": {"Format": null}},
		{"name": "B", "deployed": {"attributes": [
			{"name": "a", "value": "{runtimeVersion}"},
			{"name": "b", "value": "{environment}:{instanceId}"}
		]}},
		{"name": "C", "deployed": {"byEnvironment": {"values": {"production": "{x}"}, "otherwise": "y"}}}`, 1)
	if _, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(setup)}); err != nil {
		t.Fatal(err)
	}
}

func TestParseContractRefusesAFileNotNamedForARuntimeVersion(t *testing.T) {
	for _, name := range []string{"v9.json", "8.json", "-1.json", "09.json", "9", "10000.json"} {
		t.Run(name, func(t *testing.T) {
			files := map[string][]byte{"9.json": []byte(validSetup), name: []byte(validSetup)}
			if _, err := ParseContract([]byte(validContract), files); err == nil {
				t.Errorf("ParseContract reads %s", name)
			}
		})
	}
}

// Each case changes the valid contract or the valid setup so that something this model reads is missing or wrong.
func TestParseContractRefusesWhatItReadsWhenItIsMissingOrNotValid(t *testing.T) {
	cases := map[string]struct{ contract, setup string }{
		"an empty contract":                 {contract: `{}`},
		"a label without a name":            {contract: strings.Replace(validContract, `"a"`, `""`, 1)},
		"two labels with one name":          {contract: strings.Replace(validContract, `"b"`, `"a"`, 1)},
		"a base image label without a name": {contract: strings.Replace(validContract, `"g"`, `""`, 1)},
		"two base image labels with one name": {
			contract: strings.Replace(validContract, `"g"`, `"f"`, 1),
		},
		"no forms app versions": {
			contract: strings.Replace(
				validContract,
				`[{"runtimeVersion": 9, "libraryVersions": {"from": "9.0.0", "before": "10.0.0"}}]`,
				`[]`,
				1,
			),
		},
		"a version without a file": {
			contract: strings.Replace(validContract, `"runtimeVersion": 9`, `"runtimeVersion": 10`, 1),
		},
		"a range without versions": {contract: strings.Replace(validContract, `"from": "9.0.0"`, `"from": ""`, 1)},
		"no ports":                 {setup: strings.Replace(validSetup, `[{"name": "http", "port": 5005}]`, `[]`, 1)},
		"a port's name": {
			setup: strings.Replace(validSetup, `"name": "http", "port": 5005`, `"name": "HTTP", "port": 5005`, 1),
		},
		"a port's number": {setup: strings.Replace(validSetup, `"port": 5005`, `"port": 0`, 1)},
		"a path without a slash": {
			setup: strings.Replace(validSetup, `"path": "/{org}/{app}/"`, `"path": "{org}"`, 1),
		},
		"a health check's path": {setup: strings.Replace(validSetup, `"path": "/health/startup"`, `"path": ""`, 1)},
		"a route to no port": {
			setup: strings.Replace(validSetup, `"/{org}/{app}/", "port": "http"`, `"/{org}/{app}/", "port": "web"`, 1),
		},
		"a health check to no port": {
			setup: strings.Replace(validSetup, `"readiness": {"port": "http"`, `"readiness": {"port": "web"`, 1),
		},
		"a value without a source": {
			setup: strings.Replace(validSetup, `"deployed": {"value": "x"}`, `"deployed": {}`, 1),
		},
		"a value with two sources": {
			setup: strings.Replace(validSetup, `{"value": "x"}`, `{"value": "x", "format": "{app}"}`, 1),
		},
		"a value without a name": {setup: strings.Replace(validSetup, `"name": "A"`, `"name": ""`, 1)},
		"a deployed value studioctl chooses": {
			setup: strings.Replace(validSetup, `{"value": "x"}`, `{"studioctl": {"optional": true}}`, 1),
		},
		"a local run value by environment": {
			setup: strings.Replace(validSetup, `{"value": "x"}`,
				`{"value": "x"}, "localRun": {"byEnvironment": {"values": {}, "otherwise": "y"}}`, 1),
		},
		"a local run value with the environment": {
			setup: strings.Replace(validSetup, `{"value": "x"}`,
				`{"value": "x"}, "localRun": {"format": "{environment}"}`, 1),
		},
		"a local run value studioctl chooses, without whether it is optional": {
			setup: strings.Replace(validSetup, `{"value": "x"}`, `{"value": "x"}, "localRun": {"studioctl": {}}`, 1),
		},
		"a directory without name": {setup: strings.Replace(validSetup, `"name": "app-secrets"`, `"name": ""`, 1)},
		"no runtime directory":     {setup: strings.Replace(validSetup, `"runtimeDirectory"`, `"other"`, 1)},
		"no routes": {
			setup: strings.Replace(validSetup, `"routes": [{"path": "/{org}/{app}/", "port": "http"}],`, ``, 1),
		},
		"no startup values": {
			setup: strings.Replace(validSetup, `"startupValues": [{"name": "A", "deployed": {"value": "x"}}],`, ``, 1),
		},
		"a directory without files": {
			setup: strings.Replace(validSetup, `{"name": "app-secrets", "files": []}`, `{"name": "app-secrets"}`, 1),
		},
		"by environment without otherwise": {
			setup: strings.Replace(
				validSetup,
				`{"value": "x"}`,
				`{"byEnvironment": {"values": {"production": "x"}}}`,
				1,
			),
		},
		"null routes": {setup: strings.Replace(validSetup, `"routes": [`, `"routes": null, "x": [`, 1)},
		"a key in another case": {
			setup: strings.Replace(validSetup, `"routes": [`, `"ROUTES": [], "routes": [`, 1),
		},
		"a key twice": {setup: strings.Replace(validSetup, `"routes": [`, `"routes": [], "routes": [`, 1)},
		"a label twice": {
			contract: strings.Replace(validContract, `"appSpec": "c"`, `"appSpec": "c", "appSpec": "d"`, 1),
		},
		"a range that ends at no version": {
			contract: strings.Replace(validContract, `"before": "10.0.0"`, `"before": "nine"`, 1),
		},
		"a range that starts at no version": {
			contract: strings.Replace(validContract, `"from": "9.0.0"`, `"from": "nine"`, 1),
		},
		"no runtime configuration": {
			setup: strings.Replace(validSetup, `"runtimeConfiguration": {"A:B"`, `"other": {"A:B"`, 1),
		},
		"no features":    {setup: strings.Replace(validSetup, `"features": {`, `"other": {`, 1)},
		"no requirement": {setup: strings.Replace(validSetup, `{"required": "optional", `, `{`, 1)},
		"an unknown requirement": {
			setup: strings.Replace(validSetup, `"required": "optional"`, `"required": "sometimes"`, 1),
		},
		"a requirement of no feature": {
			setup: strings.Replace(validSetup, `{"feature": "eFormidling"}`, `{"feature": "payment"}`, 1),
		},
		"a key every app gets that needs a feature": {
			setup: strings.Replace(
				validSetup,
				`"A:B": {"required": "always"`,
				`"A:B": {"required": {"feature": "eFormidling"}`,
				1,
			),
		},
		"a key in another file": {
			setup: strings.Replace(validSetup, `"deployed": "common"`, `"deployed": "secrets"`, 1),
		},
		"a key without localRun": {setup: strings.Replace(validSetup, `, "localRun": true}}`, `}}`, 1)},
		"a key unavailable in prod": {
			setup: strings.Replace(validSetup, `"unavailableIn": ["at22"]`, `"unavailableIn": ["prod"]`, 1),
		},
		"a feature only in no environment": {
			setup: strings.Replace(validSetup, `"onlyIn": ["production", "tt02"]`, `"onlyIn": ["Production"]`, 1),
		},
		"an unknown placeholder": {
			setup: strings.Replace(validSetup, `{"value": "x"}`, `{"format": "{namespace}"}`, 1),
		},
		"a placeholder in another case": {
			setup: strings.Replace(validSetup, `{"value": "x"}`, `{"format": "{App}"}`, 1),
		},
		"an unclosed placeholder": {
			setup: strings.Replace(validSetup, `{"value": "x"}`, `{"format": "{app"}`, 1),
		},
		"an unknown placeholder in an attribute": {
			setup: strings.Replace(
				validSetup, `{"value": "x"}`, `{"attributes": [{"name": "a", "value": "{org}-{team}"}]}`, 1,
			),
		},
	}
	for name, change := range cases {
		t.Run(name, func(t *testing.T) {
			contract, setup := change.contract, change.setup
			if contract == "" {
				contract = validContract
			}
			if setup == "" {
				setup = validSetup
			}
			if contract == validContract && setup == validSetup {
				t.Fatal("the case changes nothing")
			}
			if _, err := ParseContract([]byte(contract), map[string][]byte{"9.json": []byte(setup)}); err == nil {
				t.Error("ParseContract reads it")
			}
		})
	}
}

func TestSpecThatNoReaderMadeDoesNotMarshal(t *testing.T) {
	if data, err := (Spec{}).MarshalJSON(); err == nil {
		t.Errorf("Spec{} marshals to %q", data)
	}
}
