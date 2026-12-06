package charttest

import (
	"bytes"
	"encoding/json"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"

	"sigs.k8s.io/yaml"

	"altinn.studio/app-chart/test/deploy"
)

// platformProxy is the platform proxy's address in a runtime cluster (src/Runtime/platform-proxy).
const platformProxy = "http://platform-proxy.runtime-platform-proxy.svc.cluster.local"

// onlyV8 are the v8 setup's environment variables that runtime version 9 gets another way: the environment as a
// startup value, and the app's secrets in the runtime directory.
func onlyV8(name string) bool {
	return name == "ASPNETCORE_ENVIRONMENT" || strings.HasPrefix(name, "RUNTIME_APP_SECRETS_")
}

// Runtime version 9's runtime configuration has every value the v8 setup has, the same, except that the platform's
// APIs go through the platform proxy. So a value can't differ between the setups by accident. v8 apps get nothing
// for OpenTelemetry, which the app libraries would read.
func TestRuntimeConfigurationMatchesTheV8Setup(t *testing.T) {
	root, err := deploy.RepositoryRoot()
	if err != nil {
		t.Fatal(err)
	}
	appsConfig := filepath.Join(root, "infra/runtime/apps-config")
	entries, err := os.ReadDir(appsConfig)
	if err != nil {
		t.Fatal(err)
	}
	for _, entry := range entries {
		if !entry.IsDir() || entry.Name() == "base" {
			continue
		}
		t.Run(entry.Name(), func(t *testing.T) {
			configMaps := renderConfigMaps(t, filepath.Join(appsConfig, entry.Name()))
			v8 := configMaps["apps-runtime-common-config-env"]
			v9 := map[string]string{}
			for _, file := range []string{"10-common.json", "20-environment.json"} {
				var document map[string]any
				if err := json.Unmarshal([]byte(configMaps["app-runtime-9-config"][file]), &document); err != nil {
					t.Fatalf("%s: %v", file, err)
				}
				flatten(document, "", v9)
			}

			for name, value := range v8 {
				if strings.HasPrefix(name, "OTEL_") {
					t.Errorf("v8 apps get %s", name)
				}
				if onlyV8(name) {
					continue
				}
				got, ok := v9[name]
				switch {
				case !ok:
					t.Errorf("runtime version 9 has no %s", name)
				case throughProxy(name, value):
					if want := platformProxy + pathOf(t, value); got != want {
						t.Errorf("%s is %s, not the platform proxy's %s", name, got, want)
					}
				case got != value:
					t.Errorf("%s is %s in runtime version 9 and %s in v8", name, got, value)
				}
			}
			for name := range v9 {
				if _, ok := v8[name]; !ok {
					t.Errorf("only runtime version 9 has %s", name)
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

// flatten writes a JSON document's values by the names .NET's environment variables give them, such as
// PlatformSettings__ApiStorageEndpoint.
func flatten(document map[string]any, prefix string, into map[string]string) {
	for key, value := range document {
		name := key
		if prefix != "" {
			name = prefix + "__" + key
		}
		if nested, ok := value.(map[string]any); ok {
			flatten(nested, name, into)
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
