package app_test

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
	"altinn.studio/common/snapshot"
	appsvc "altinn.studio/studioctl/internal/cmd/app"
	"altinn.studio/studioctl/internal/config"
	repocontext "altinn.studio/studioctl/internal/context"
)

// The runtime directory a local run writes, for each kind of run.
func TestRuntimeDirectory(t *testing.T) {
	t.Parallel()

	for _, container := range []bool{false, true} {
		name := "native"
		if container {
			name = "container"
		}
		t.Run(name, func(t *testing.T) {
			t.Parallel()

			snapshot.MatchJSON(t, writtenRuntimeDirectory(t, container), "")
		})
	}
}

// Every key of runtime configuration that the contract requires always and studioctl supplies in a local run is in
// the files, so a v9 app's startup check passes in a local run.
func TestRuntimeDirectoryHasEveryRequiredValueOfALocalRun(t *testing.T) {
	t.Parallel()

	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatalf("ParseContract() error = %v", err)
	}
	setup, ok := contract.Find(9)
	if !ok {
		t.Fatal("the contract has no runtime version 9")
	}
	written := writtenRuntimeDirectory(t, false)

	for _, keys := range []map[string]app.ConfigurationKey{setup.RuntimeConfiguration, setup.FormsApp.RuntimeConfiguration} {
		for name, key := range keys {
			if !key.LocalRun || !key.Required.Always {
				continue
			}
			if !hasKey(written, name) {
				t.Errorf("%s is required always, and the runtime directory of a local run does not have it", name)
			}
		}
	}
}

// A local run writes an empty file for each app secrets file every app has. An optional one, such as postgresql.json,
// is there only when the developer puts it there.
func TestRuntimeDirectoryHasNoOptionalAppSecretsFile(t *testing.T) {
	t.Parallel()

	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatalf("ParseContract() error = %v", err)
	}
	setup, ok := contract.Find(9)
	if !ok {
		t.Fatal("the contract has no runtime version 9")
	}
	written := writtenRuntimeDirectory(t, false)

	optional := 0
	for _, file := range setup.RuntimeDirectory.AppSecrets.Files {
		_, found := written[setup.RuntimeDirectory.AppSecrets.Name+"/"+file.Name]
		if file.Optional {
			optional++
		}
		if found == file.Optional {
			t.Errorf("%s: written %v, optional %v", file.Name, found, file.Optional)
		}
	}
	if optional == 0 {
		t.Error("the contract has no optional app secrets file to check")
	}
}

// An app without a runtime version gets the setup v8 apps have, which has no runtime directory to write.
func TestAV8AppGetsNoRuntimeConfiguration(t *testing.T) {
	t.Parallel()

	home := t.TempDir()
	service := appsvc.NewService(&config.Config{Home: home, Version: config.NewVersion("test-version")})
	appPath := t.TempDir()
	writeAppMetadata(t, appPath, `{"id":"ttd/test-app"}`)
	writeAppProject(t, appPath)
	if _, err := service.BuildDotnetRunSpec(
		t.Context(), appPath, nil, nil, defaultTopology(), appsvc.DotnetRunOptions{Setup: appsvc.V8Setup()},
	); err != nil {
		t.Fatalf("BuildDotnetRunSpec() error = %v", err)
	}

	runtimeConfig := filepath.Join(home, "apps", "ttd", "test-app", "runtime", "runtime-config")
	if _, err := os.Stat(runtimeConfig); !os.IsNotExist(err) {
		t.Errorf("%s exists, which only an app on a runtime version gets", runtimeConfig)
	}
}

func writtenRuntimeDirectory(t *testing.T, container bool) map[string]map[string]any {
	t.Helper()

	home := t.TempDir()
	service := appsvc.NewService(&config.Config{Home: home, Version: config.NewVersion("test-version")})
	appPath := t.TempDir()
	writeAppMetadata(t, appPath, `{"id":"ttd/test-app"}`)
	if container {
		if _, err := service.BuildDockerRunSpec(
			repocontext.Detection{AppRoot: appPath, InAppRepo: true},
			nil,
			defaultTopology(),
			appsvc.DockerRunOptions{Setup: appsvc.RuntimeVersionSetup(9)},
		); err != nil {
			t.Fatalf("BuildDockerRunSpec() error = %v", err)
		}
	} else {
		writeAppProject(t, appPath)
		if _, err := service.BuildDotnetRunSpec(
			t.Context(),
			appPath,
			nil,
			nil,
			defaultTopology(),
			appsvc.DotnetRunOptions{Setup: appsvc.RuntimeVersionSetup(9)},
		); err != nil {
			t.Fatalf("BuildDotnetRunSpec() error = %v", err)
		}
	}

	runtimeDir := filepath.Join(home, "apps", "ttd", "test-app", "runtime")
	files := map[string]map[string]any{}
	for _, subdirectory := range []string{"runtime-config", "app-secrets"} {
		entries, err := os.ReadDir(filepath.Join(runtimeDir, subdirectory))
		if err != nil {
			t.Fatalf("read %s: %v", subdirectory, err)
		}
		for _, entry := range entries {
			data, err := os.ReadFile(filepath.Join(runtimeDir, subdirectory, entry.Name()))
			if err != nil {
				t.Fatalf("read %s: %v", entry.Name(), err)
			}
			var contents map[string]any
			if err := json.Unmarshal(data, &contents); err != nil {
				t.Fatalf("%s is not JSON: %v", entry.Name(), err)
			}
			files[subdirectory+"/"+entry.Name()] = contents
		}
	}
	return files
}

func hasKey(files map[string]map[string]any, name string) bool {
	for _, contents := range files {
		var value any = contents
		for segment := range strings.SplitSeq(name, ":") {
			section, ok := value.(map[string]any)
			if !ok {
				value = nil
				break
			}
			value = section[segment]
		}
		if text, ok := value.(string); ok && text != "" {
			return true
		}
	}
	return false
}
