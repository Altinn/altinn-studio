package app

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"

	"altinn.studio/studioctl/internal/osutil"
)

// The startup values a local run gets, as runtime version 9's setup gives a deployed app.
const (
	EnvRuntimeDirectory = "ALTINN_RUNTIME_DIRECTORY"
	envEnvironment      = "ALTINN_ENVIRONMENT"
	envAppVersion       = "ALTINN_APP_VERSION"
	localEnvironment    = "local"
	localAppVersion     = "local"
	// ContainerRuntimeDir is where studioctl mounts the runtime directory when the app runs in a container, where
	// runtime version 9's setup mounts it in a deployed app.
	ContainerRuntimeDir = "/mnt/altinn-runtime"
)

// localRunVersion is the runtime version whose runtime directory a local run gets.
const localRunVersion app.RuntimeVersion = 9

var errContractWithoutVersion = errors.New("the app contract has no runtime version 9")

// writeRuntimeDirectory writes the runtime directory a v9 app reads in a local run: the runtime configuration
// studioctl gives the app, taken from the environment it starts the app with, and an empty app secrets file unless
// there is one. The provisioned secrets are already in it, since the secrets directory is its subdirectory. It is
// written before every run, since some values, such as the port, differ between runs.
func writeRuntimeDirectory(dir string, env []string) error {
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		return fmt.Errorf("read the app contract: %w", err)
	}
	setup, ok := contract.Find(localRunVersion)
	if !ok {
		return errContractWithoutVersion
	}

	configDir := filepath.Join(dir, setup.RuntimeDirectory.RuntimeConfiguration.Name)
	secretsDir := filepath.Join(dir, setup.RuntimeDirectory.AppSecrets.Name)
	for _, subdirectory := range []string{configDir, secretsDir} {
		if err := os.MkdirAll(subdirectory, osutil.DirPermOwnerOnly); err != nil {
			return fmt.Errorf("create %s: %w", subdirectory, err)
		}
	}

	files := runtimeConfiguration(setup, newAppEnv(env).values)
	for _, file := range setup.RuntimeDirectory.RuntimeConfiguration.Files {
		if file.Optional {
			continue
		}
		if err := writeJSON(filepath.Join(configDir, file.Name), files[file.Name]); err != nil {
			return err
		}
	}
	for _, file := range setup.RuntimeDirectory.AppSecrets.Files {
		path := filepath.Join(secretsDir, file.Name)
		if _, err := os.Stat(path); !errors.Is(err, os.ErrNotExist) {
			continue
		}
		if err := writeJSON(path, map[string]any{}); err != nil {
			return err
		}
	}
	return nil
}

// runtimeConfiguration is the contents of each runtime configuration file, by name: the value of every key a local run
// gets, from the environment studioctl starts the app with. The contract lists the files in the order they apply,
// the common file first and the environment's next.
func runtimeConfiguration(setup app.RuntimeVersionSetup, values map[string]string) map[string]map[string]any {
	configFiles := setup.RuntimeDirectory.RuntimeConfiguration.Files
	files := map[string]map[string]any{configFiles[0].Name: {}, configFiles[1].Name: {}}
	for name, key := range localRunKeys(setup) {
		value := values[strings.ReplaceAll(name, ":", "__")]
		if value == "" {
			continue
		}
		file := configFiles[1].Name
		if key.Deployed == app.CommonConfiguration {
			file = configFiles[0].Name
		}
		setNested(files[file], strings.Split(name, ":"), value)
	}
	return files
}

// localRunKeys is every key of runtime configuration that studioctl supplies in a local run.
func localRunKeys(setup app.RuntimeVersionSetup) map[string]app.ConfigurationKey {
	keys := map[string]app.ConfigurationKey{}
	for _, all := range []map[string]app.ConfigurationKey{
		setup.RuntimeConfiguration,
		setup.FormsApp.RuntimeConfiguration,
	} {
		for name, key := range all {
			if key.LocalRun {
				keys[name] = key
			}
		}
	}
	return keys
}

func setNested(target map[string]any, path []string, value string) {
	for _, segment := range path[:len(path)-1] {
		child, ok := target[segment].(map[string]any)
		if !ok {
			child = map[string]any{}
			target[segment] = child
		}
		target = child
	}
	target[path[len(path)-1]] = value
}

func writeJSON(path string, contents map[string]any) error {
	// encoding/json writes map keys in sorted order, so a file only changes when a value does.
	data, err := json.MarshalIndent(contents, "", "  ")
	if err != nil {
		return fmt.Errorf("encode %s: %w", path, err)
	}
	if err := osutil.WriteFileAtomic(
		path,
		append(data, '\n'),
		osutil.AtomicWriteOptions{Perm: osutil.FilePermOwnerOnly, OwnerOnly: true},
	); err != nil {
		return fmt.Errorf("write %s: %w", path, err)
	}
	return nil
}
