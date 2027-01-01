package app

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"altinn.studio/common/domain/app"

	"altinn.studio/studioctl/internal/envtopology"
	"altinn.studio/studioctl/internal/osutil"
)

// ContainerRuntimeDir is where studioctl mounts the runtime directory when the app runs in a container, where a
// runtime version's setup mounts it in a deployed app.
const ContainerRuntimeDir = "/mnt/altinn-runtime"

// writeRuntimeDirectory writes the runtime directory an app on a runtime version reads in a local run: the runtime
// configuration studioctl gives the app, from values, and an empty app secrets file unless there is one. The
// provisioned secrets are already in it, since the secrets directory is its subdirectory. It is written before every
// run, since some values, such as the port, differ between runs.
func writeRuntimeDirectory(dir string, setup app.RuntimeVersionSetup, values map[string]string) error {
	configDir := filepath.Join(dir, setup.RuntimeDirectory.RuntimeConfiguration.Name)
	secretsDir := filepath.Join(dir, setup.RuntimeDirectory.AppSecrets.Name)
	for _, subdirectory := range []string{configDir, secretsDir} {
		if err := os.MkdirAll(subdirectory, osutil.DirPermOwnerOnly); err != nil {
			return fmt.Errorf("create %s: %w", subdirectory, err)
		}
	}

	files := runtimeConfiguration(setup, values)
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

// netsServiceFile is where a v9 app finds localtest's Nets Easy fake: a file in its provisioned secrets, which is
// where the runtime writes the settings of each service it provisions for an app, and which the app libraries read
// as configuration. The runtime configuration is not the place, since a deployed app's Nets settings are its own.
const netsServiceFile = "nets.json"

// writeNetsService writes netsFakeDefaults into the provisioned secrets directory as a provisioned service. A
// provisioned service ranks above environment variables, so a setting the shell sets is left out of the file, and the
// shell's value applies, as it does for a v8 app. There is no file when the shell chooses another Nets
// (netsChosenByShell).
func writeNetsService(dir string, current []string, topology envtopology.Local) error {
	shell := newAppEnv(current).values
	settings := map[string]any{}
	if !netsChosenByShell(current) {
		for key, value := range netsFakeDefaults(newAppEndpointConfig(topology)) {
			if _, set := shell[key]; set {
				continue
			}
			setNested(settings, strings.Split(key, "__"), value)
		}
	}
	path := filepath.Join(dir, netsServiceFile)
	if len(settings) == 0 {
		if err := os.Remove(path); err != nil && !errors.Is(err, os.ErrNotExist) {
			return fmt.Errorf("remove %s: %w", path, err)
		}
		return nil
	}
	return writeJSON(path, settings)
}
