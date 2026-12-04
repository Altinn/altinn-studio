package appcontract

import (
	"slices"
	"strings"
	"testing"
)

func TestContractFollowsItsSchema(t *testing.T) {
	schema, err := compile(contractSchemaID, map[string][]byte{
		contractSchemaID: contractSchemaJSON,
		appSchemaID:      appSchemaJSON,
	})
	if err != nil {
		t.Fatal(err)
	}
	document, err := decodeYAML(contractJSON)
	if err != nil {
		t.Fatal(err)
	}
	if err := schema.Validate(document); err != nil {
		t.Fatal(err)
	}
}

func TestLoadReadsEveryField(t *testing.T) {
	if _, err := Load(); err != nil {
		t.Fatal(err)
	}
}

func TestRuntimeVersionsAreAscendingAndEachOnce(t *testing.T) {
	contract := load(t)
	for i := 1; i < len(contract.RuntimeVersions); i++ {
		if contract.RuntimeVersions[i-1].Version >= contract.RuntimeVersions[i].Version {
			t.Errorf(
				"runtime version %d comes after %d",
				contract.RuntimeVersions[i].Version,
				contract.RuntimeVersions[i-1].Version,
			)
		}
	}
}

func TestSetupsGiveStartupValuesTheContractDefines(t *testing.T) {
	contract := load(t)
	for _, version := range contract.RuntimeVersions {
		for _, name := range version.Setup.StartupValues {
			if _, ok := contract.StartupValues[name]; !ok {
				t.Errorf("runtime version %d gives %s, which startupValues does not define", version.Version, name)
			}
		}
		values := version.Setup.StartupValues
		if (len(version.Setup.RuntimeDirectory) > 0) != slices.Contains(values, "ALTINN_RUNTIME_DIRECTORY") {
			t.Errorf(
				"runtime version %d gives the runtime directory without ALTINN_RUNTIME_DIRECTORY, or the reverse",
				version.Version,
			)
		}
		if version.Setup.DataProtectionKeys != slices.Contains(values, "ALTINN_KEYS_DIRECTORY") {
			t.Errorf(
				"runtime version %d gives data protection keys without ALTINN_KEYS_DIRECTORY, or the reverse",
				version.Version,
			)
		}
	}
}

func TestRuntimeDirectoryNamesAreDistinct(t *testing.T) {
	directory := load(t).RuntimeDirectory
	subdirectories := []Subdirectory{directory.RuntimeConfiguration, directory.AppSecrets, directory.ProvisionedSecrets}
	seen := map[string]bool{}
	for _, subdirectory := range subdirectories {
		if seen[subdirectory.Name] {
			t.Errorf("two subdirectories are named %s", subdirectory.Name)
		}
		seen[subdirectory.Name] = true
		files := map[string]bool{}
		for _, file := range subdirectory.Files {
			if files[file.Name] || !strings.HasSuffix(file.Name, ".json") {
				t.Errorf("%s/%s is there twice or is not JSON", subdirectory.Name, file.Name)
			}
			files[file.Name] = true
		}
	}
}

func TestConfigurationFilesAreListedInTheOrderTheyLoad(t *testing.T) {
	directory := load(t).RuntimeDirectory
	for _, subdirectory := range []Subdirectory{directory.RuntimeConfiguration, directory.AppSecrets} {
		names := make([]string, 0, len(subdirectory.Files))
		for _, file := range subdirectory.Files {
			names = append(names, file.Name)
		}
		if !slices.IsSorted(names) {
			t.Errorf("%s lists %v, which is not the order they load in", subdirectory.Name, names)
		}
	}
}

func TestConfigurationOrderEndsWithAppSecretsThenRuntimeConfiguration(t *testing.T) {
	order := load(t).ConfigurationOrder
	if len(order) < 2 || order[len(order)-2].Source != "appSecrets" ||
		order[len(order)-1].Source != "runtimeConfiguration" {
		t.Errorf("the configuration order ends with %v", order)
	}
}

func TestKeysNameOnlyFeaturesTheContractDefines(t *testing.T) {
	contract := load(t)
	for name, key := range contract.RuntimeConfiguration {
		if _, ok := contract.Features[key.Required.Feature]; key.Required.Level == "feature" && !ok {
			t.Errorf("%s needs feature %s, which features does not define", name, key.Required.Feature)
		}
	}
}

func TestRequiredKeysReachEveryRun(t *testing.T) {
	for name, key := range load(t).RuntimeConfiguration {
		if key.Required.Level == "always" && (key.Deployed == nil || !key.LocalRun || len(key.UnavailableIn) > 0) {
			t.Errorf("%s is required, but some deployed app or local run does not get it", name)
		}
	}
}

func TestFeatureKeysLeaveOutLocalRunsOnlyWhereTheFeatureIsUnavailable(t *testing.T) {
	contract := load(t)
	for name, key := range contract.RuntimeConfiguration {
		if key.Required.Level != "feature" || key.LocalRun {
			continue
		}
		unavailable := contract.Features[key.Required.Feature].UnavailableIn
		if !slices.ContainsFunc(unavailable, func(u Unavailable) bool { return u.Where == "localRun" }) {
			t.Errorf("%s leaves out local runs, where %s is available", name, key.Required.Feature)
		}
	}
}

func TestNoKeyIsAStartupValue(t *testing.T) {
	contract := load(t)
	for name := range contract.RuntimeConfiguration {
		if _, ok := contract.StartupValues[strings.ReplaceAll(name, ":", "__")]; ok {
			t.Errorf("%s is also a startup value", name)
		}
	}
}

func load(t *testing.T) Contract {
	t.Helper()
	contract, err := Load()
	if err != nil {
		t.Fatal(err)
	}
	return contract
}
