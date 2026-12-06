package app

import (
	"strings"
	"testing"
)

const (
	validContract = `{
		"imageLabels": {"runtimeVersion": "a", "formsAppLibraryVersion": "b", "appSpec": "c"},
		"formsApp": {"runtimeVersions": [{"runtimeVersion": 9, "libraryVersions": {"from": "9.0.0", "before": "10.0.0"}}]}
	}`
	validSetup = `{
		"ports": [{"name": "http", "port": 5005}],
		"routes": [{"path": "/{org}/{app}/", "port": "http"}],
		"health": {
			"startup": {"port": "http", "path": "/health"},
			"readiness": {"port": "http", "path": "/health"},
			"liveness": {"port": "http", "path": "/health"}
		},
		"startupValues": [{"name": "A", "deployed": {"value": "x"}}],
		"runtimeDirectory": {
			"runtimeConfiguration": {"name": "runtime-config", "files": []},
			"appSecrets": {"name": "app-secrets", "files": []},
			"provisionedSecrets": {"name": "provisioned-secrets", "files": [{"name": "maskinporten.json"}]}
		},
		"formsApp": {}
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

// The model reads only some of the contract, and leaves the rest, such as localRun, to the .NET model.
func TestParseContractReadsEveryPlaceholderAndSkipsWhatItDoesNotRead(t *testing.T) {
	setup := strings.Replace(validSetup, `{"name": "A", "deployed": {"value": "x"}}`, `
		{"name": "A", "deployed": {"format": "{org}/{app} {appVersion}"}, "localRun": {"Format": null}},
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
		"an empty contract":        {contract: `{}`},
		"a label without a name":   {contract: strings.Replace(validContract, `"a"`, `""`, 1)},
		"two labels with one name": {contract: strings.Replace(validContract, `"b"`, `"a"`, 1)},
		"no forms app versions": {
			contract: `{"imageLabels": {"runtimeVersion": "a", "formsAppLibraryVersion": "b", "appSpec": "c"}, "formsApp": {"runtimeVersions": []}}`,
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
		"a health check's path": {setup: strings.Replace(validSetup, `"path": "/health"`, `"path": ""`, 1)},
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
		"a value without a name":   {setup: strings.Replace(validSetup, `"name": "A"`, `"name": ""`, 1)},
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
		"an empty range": {
			contract: strings.Replace(validContract, `"before": "10.0.0"`, `"before": "9.0.0"`, 1),
		},
		"a range that ends at its start in another case": {
			contract: strings.Replace(
				strings.Replace(validContract, `"from": "9.0.0"`, `"from": "9.0.0-rc.1"`, 1),
				`"before": "10.0.0"`,
				`"before": "9.0.0-RC.1"`,
				1,
			),
		},
		"a range that ends at its start with another build": {
			contract: strings.Replace(
				strings.Replace(validContract, `"from": "9.0.0"`, `"from": "9.0.0-rc.1"`, 1),
				`"before": "10.0.0"`,
				`"before": "9.0.0-rc.1+other"`,
				1,
			),
		},
		"a range that ends before its start": {
			contract: strings.Replace(
				strings.Replace(validContract, `"from": "9.0.0"`, `"from": "9.0.0-rc.1"`, 1),
				`"before": "10.0.0"`,
				`"before": "8.11.0"`,
				1,
			),
		},
		"a range that ends at no version": {
			contract: strings.Replace(validContract, `"before": "10.0.0"`, `"before": "nine"`, 1),
		},
		"a range that starts at no version": {
			contract: strings.Replace(validContract, `"from": "9.0.0"`, `"from": "nine"`, 1),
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
