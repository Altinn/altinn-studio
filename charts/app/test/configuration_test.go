package charttest

import (
	"bytes"
	"encoding/json"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strings"
	"testing"

	"sigs.k8s.io/yaml"

	appcontract "altinn.studio/app-contract"

	"altinn.studio/app-chart/test/deploy"
)

// platformProxy is the platform proxy's address in a runtime cluster (src/Runtime/platform-proxy).
const platformProxy = "http://platform-proxy.runtime-platform-proxy.svc.cluster.local"

// The runtime configuration's files, by the name the contract gives each: common and environment.
var configurationFiles = map[string]string{"common": "10-common.json", "environment": "20-environment.json"}

// environments are the overlays of infra/runtime/apps-config, by the environment's name as deployment/app.yaml
// names it.
func environments(t *testing.T) map[string]string {
	t.Helper()
	root, err := deploy.RepositoryRoot()
	if err != nil {
		t.Fatal(err)
	}
	appsConfig := filepath.Join(root, "infra/runtime/apps-config")
	entries, err := os.ReadDir(appsConfig)
	if err != nil {
		t.Fatal(err)
	}
	overlays := map[string]string{}
	for _, entry := range entries {
		if !entry.IsDir() || entry.Name() == "base" {
			continue
		}
		name := entry.Name()
		if name == "prod" {
			name = "production"
		}
		overlays[name] = filepath.Join(appsConfig, entry.Name())
	}
	return overlays
}

// runtimeConfiguration reads runtime version 9's runtime configuration in the overlay, each value by its name with
// separator between the sections, and the file it is in.
func runtimeConfiguration(t *testing.T, configMap map[string]string, separator string) (map[string]string, map[string]string) {
	t.Helper()
	values, files := map[string]string{}, map[string]string{}
	for deployed, file := range configurationFiles {
		var document map[string]any
		if err := json.Unmarshal([]byte(configMap[file]), &document); err != nil {
			t.Fatalf("%s: %v", file, err)
		}
		inFile := map[string]string{}
		flatten(document, "", separator, inFile)
		for name, value := range inFile {
			if _, twice := files[name]; twice {
				t.Errorf("%s is in both files", name)
			}
			values[name], files[name] = value, deployed
		}
	}
	return values, files
}

// configurationKey is what runtime-versions/9.json says about a key of the runtime configuration.
type configurationKey struct {
	Required      json.RawMessage `json:"required"`
	Deployed      string          `json:"deployed"`
	UnavailableIn []string        `json:"unavailableIn"`
}

// Runtime version 9's runtime configuration has, in every environment, every key the contract says a deployed app
// gets, in the file the contract names: all of them, but those of a feature the environment lacks and those
// unavailable in it. It has no other keys.
func TestRuntimeConfigurationHasWhatTheContractSays(t *testing.T) {
	var contract struct {
		RuntimeConfiguration map[string]configurationKey `json:"runtimeConfiguration"`
		FormsApp             struct {
			RuntimeConfiguration map[string]configurationKey `json:"runtimeConfiguration"`
			Features             map[string]struct {
				OnlyIn []string `json:"onlyIn"`
			} `json:"features"`
		} `json:"formsApp"`
	}
	if err := json.Unmarshal(appcontract.RuntimeVersions()["9.json"], &contract); err != nil {
		t.Fatal(err)
	}
	keys := map[string]configurationKey{}
	for _, section := range []map[string]configurationKey{
		contract.RuntimeConfiguration, contract.FormsApp.RuntimeConfiguration,
	} {
		for name, key := range section {
			if key.Deployed != "" {
				keys[name] = key
			}
		}
	}
	if len(keys) == 0 {
		t.Fatal("the contract has no runtime configuration")
	}

	for environment, overlay := range environments(t) {
		t.Run(environment, func(t *testing.T) {
			_, files := runtimeConfiguration(t, renderConfigMaps(t, overlay)["app-runtime-9-config"], ":")
			for name, key := range keys {
				want := !slices.Contains(key.UnavailableIn, environment)
				var feature struct {
					Feature string `json:"feature"`
				}
				if json.Unmarshal(key.Required, &feature) == nil && feature.Feature != "" {
					onlyIn := contract.FormsApp.Features[feature.Feature].OnlyIn
					want = want && (onlyIn == nil || slices.Contains(onlyIn, environment))
				}
				file, ok := files[name]
				switch {
				case want && !ok:
					t.Errorf("%s is missing", name)
				case !want && ok:
					t.Errorf("%s is there, which the contract says %s lacks", name, environment)
				case ok && file != key.Deployed:
					t.Errorf("%s is in the %s file, not the %s file", name, file, key.Deployed)
				}
			}
			for name := range files {
				if _, ok := keys[name]; !ok {
					t.Errorf("%s is not in the contract", name)
				}
			}
		})
	}
}

// A value runtime version 9 shares with the configuration that exists for v8 apps is the same in both, except that
// runtime version 9 calls the platform's APIs through the platform proxy. That configuration is the environment
// variables in apps-runtime-common-config-env, and the JSON in apps-runtime-common-config that apps can mount. So a
// value can't differ between them by accident. Which values runtime version 9 has is the contract's, which
// TestRuntimeConfigurationHasWhatTheContractSays checks. v8 apps get nothing for OpenTelemetry, which the app
// libraries would read.
func TestRuntimeConfigurationMatchesTheV8Setup(t *testing.T) {
	for environment, overlay := range environments(t) {
		t.Run(environment, func(t *testing.T) {
			configMaps := renderConfigMaps(t, overlay)
			v9, _ := runtimeConfiguration(t, configMaps["app-runtime-9-config"], "__")
			variables := configMaps["apps-runtime-common-config-env"]
			mountable := map[string]string{}
			for _, file := range []string{"runtime-common.json", "runtime-overrides.json"} {
				var document map[string]any
				if err := json.Unmarshal([]byte(configMaps["apps-runtime-common-config"][file]), &document); err != nil {
					t.Fatalf("apps-runtime-common-config %s: %v", file, err)
				}
				flatten(document, "", "__", mountable)
			}
			if len(variables) == 0 || len(mountable) == 0 {
				t.Fatal("the overlay has no configuration for v8 apps")
			}

			for source, v8 := range map[string]map[string]string{
				"apps-runtime-common-config-env": variables, "apps-runtime-common-config": mountable,
			} {
				for name, value := range v8 {
					if strings.HasPrefix(name, "OTEL_") {
						t.Errorf("%s gives v8 apps %s", source, name)
					}
					got, ok := v9[name]
					switch {
					case !ok:
					case throughProxy(name, value):
						if want := platformProxy + pathOf(t, value); got != want {
							t.Errorf("%s is %s, not the platform proxy's %s", name, got, want)
						}
					case got != value:
						t.Errorf("%s is %s in runtime version 9 and %s in %s", name, got, value, source)
					}
				}
			}
		})
	}
}

// throughProxy reports whether runtime version 9 calls the setting's endpoint through the platform proxy: the
// platform's APIs, which the proxy serves.
func throughProxy(name, value string) bool {
	endpoint := strings.HasPrefix(name, "PlatformSettings__") || name == "EFormidlingClientSettings__BaseUrl"
	return endpoint && strings.HasPrefix(value, "https://platform.")
}

func pathOf(t *testing.T, value string) string {
	t.Helper()
	parsed, err := url.Parse(value)
	if err != nil {
		t.Fatalf("%s: %v", value, err)
	}
	return parsed.Path
}

// flatten writes a JSON document's values by name, with separator between the sections, as in
// PlatformSettings__ApiStorageEndpoint, the name .NET gives an environment variable.
func flatten(document map[string]any, prefix, separator string, into map[string]string) {
	for key, value := range document {
		name := key
		if prefix != "" {
			name = prefix + separator + key
		}
		if nested, ok := value.(map[string]any); ok {
			flatten(nested, name, separator, into)
			continue
		}
		if text, ok := value.(string); ok {
			into[name] = text
			continue
		}
		encoded, _ := json.Marshal(value)
		into[name] = string(encoded)
	}
}

// renderConfigMaps renders an overlay of infra/runtime/apps-config and returns its ConfigMaps' data by name.
func renderConfigMaps(t *testing.T, overlay string) map[string]map[string]string {
	t.Helper()
	out, err := exec.Command("kubectl", "kustomize", overlay).Output()
	if err != nil {
		t.Fatalf("kubectl kustomize %s: %v", overlay, err)
	}
	configMaps := map[string]map[string]string{}
	for _, part := range bytes.Split(out, []byte("\n---\n")) {
		var object struct {
			Kind     string                `json:"kind"`
			Metadata struct{ Name string } `json:"metadata"`
			Data     map[string]string     `json:"data"`
		}
		if err := yaml.Unmarshal(part, &object); err != nil {
			t.Fatal(err)
		}
		if object.Kind == "ConfigMap" {
			configMaps[object.Metadata.Name] = object.Data
		}
	}
	return configMaps
}
