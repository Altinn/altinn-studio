// Package appcontract reads the contract between an app and the runtime, from the files beside it, and the app spec
// that Designer records on a release's image.
//
// It reads the parts that Go components use. Altinn.Studio.Common reads all of it and refuses what it does not know,
// so its tests check the files.
package appcontract

import (
	"embed"
	"encoding/json"
	"fmt"
	"path"
	"sort"
	"strconv"
	"strings"
)

var (
	//go:embed app-contract.json
	contractJSON []byte

	//go:embed runtime-versions/*.json
	runtimeVersionFiles embed.FS
)

const runtimeVersionDirectory = "runtime-versions"

// Contract is app-contract.json and the files of runtime-versions.
type Contract struct {
	ImageLabels     ImageLabels      `json:"imageLabels"`
	FormApp         FormApp          `json:"formApp"`
	RuntimeVersions []RuntimeVersion `json:"-"`
}

// ImageLabels names the labels that record a release on its image.
type ImageLabels struct {
	RuntimeVersion   string `json:"runtimeVersion"`
	AltinnAppVersion string `json:"altinnAppVersion"`
	AppSpec          string `json:"appSpec"`
}

// FormApp is what the contract says about apps on Altinn.App.
type FormApp struct {
	RuntimeVersions []FormAppRuntimeVersion `json:"runtimeVersions"`
}

// FormAppRuntimeVersion is the runtime version that a range of Altinn.App versions implies.
type FormAppRuntimeVersion struct {
	AltinnAppVersions VersionRange `json:"altinnAppVersions"`
	RuntimeVersion    int          `json:"runtimeVersion"`
}

// VersionRange is the Altinn.App versions from From, inclusive, to Before, exclusive.
type VersionRange struct {
	From   string `json:"from"`
	Before string `json:"before"`
}

// RuntimeVersion is what the runtime gives a deploy of a runtime version.
type RuntimeVersion struct {
	RuntimeDirectory RuntimeDirectory `json:"runtimeDirectory"`
	Pod              Pod              `json:"pod"`
	StartupValues    []StartupValue   `json:"startupValues"`
	Version          int              `json:"-"`
}

// Pod is what the app agrees with the pod around it on.
type Pod struct {
	BasePath string `json:"basePath"`
	Probes   Probes `json:"probes"`
	Port     int    `json:"port"`
}

// Probes holds the path each probe calls.
type Probes struct {
	Startup   string `json:"startup"`
	Readiness string `json:"readiness"`
	Liveness  string `json:"liveness"`
}

// StartupValue is an environment variable the runtime sets, in the order a pod sets them.
type StartupValue struct {
	Name     string      `json:"name"`
	Deployed ValueSource `json:"deployed"`
}

// ValueSource is where a startup value comes from in a deploy. One field is set. A template has the placeholders
// {org}, {app}, {appVersion} and {runtimeVersion}, and $(NAME) for a startup value set before it.
type ValueSource struct {
	Value         *string        `json:"value,omitempty"`
	ByEnvironment *ByEnvironment `json:"byEnvironment,omitempty"`
	Format        *string        `json:"format,omitempty"`
	FieldRef      *string        `json:"fieldRef,omitempty"`
	Attributes    []Attribute    `json:"attributes,omitempty"`
}

// ByEnvironment is a value for each of some environments, by the names Designer uses, and Otherwise for the rest.
type ByEnvironment struct {
	Values    map[string]string `json:"values"`
	Otherwise string            `json:"otherwise"`
}

// Attribute is an OpenTelemetry resource attribute, whose value is a template.
type Attribute struct {
	Name  string `json:"name"`
	Value string `json:"value"`
}

// RuntimeDirectory is the runtime directory's subdirectories.
type RuntimeDirectory struct {
	RuntimeConfiguration Subdirectory `json:"runtimeConfiguration"`
	AppSecrets           Subdirectory `json:"appSecrets"`
	ProvisionedSecrets   Subdirectory `json:"provisionedSecrets"`
}

// Subdirectory is a subdirectory of the runtime directory.
type Subdirectory struct {
	Name  string `json:"name"`
	Files []File `json:"files"`
}

// File is a file the runtime writes into a subdirectory.
type File struct {
	Name     string `json:"name"`
	Section  string `json:"section,omitempty"`
	Optional bool   `json:"optional,omitempty"`
}

// Load reads the contract this package was built with.
func Load() (Contract, error) {
	var contract Contract
	if err := json.Unmarshal(contractJSON, &contract); err != nil {
		return Contract{}, fmt.Errorf("read app-contract.json: %w", err)
	}
	entries, err := runtimeVersionFiles.ReadDir(runtimeVersionDirectory)
	if err != nil {
		return Contract{}, fmt.Errorf("list %s: %w", runtimeVersionDirectory, err)
	}
	for _, entry := range entries {
		version, err := readRuntimeVersion(entry.Name())
		if err != nil {
			return Contract{}, err
		}
		contract.RuntimeVersions = append(contract.RuntimeVersions, version)
	}
	sort.Slice(contract.RuntimeVersions, func(i, j int) bool {
		return contract.RuntimeVersions[i].Version < contract.RuntimeVersions[j].Version
	})
	return contract, nil
}

// RuntimeVersion returns the runtime version with the number. An older build does not know a later version, and
// returns false.
func (c Contract) RuntimeVersion(number int) (RuntimeVersion, bool) {
	for _, version := range c.RuntimeVersions {
		if version.Version == number {
			return version, true
		}
	}
	return RuntimeVersion{}, false
}

func readRuntimeVersion(name string) (RuntimeVersion, error) {
	number, err := strconv.Atoi(strings.TrimSuffix(name, ".json"))
	if err != nil {
		return RuntimeVersion{}, fmt.Errorf(
			"%s/%s is not named for a runtime version: %w",
			runtimeVersionDirectory,
			name,
			err,
		)
	}
	content, err := runtimeVersionFiles.ReadFile(path.Join(runtimeVersionDirectory, name))
	if err != nil {
		return RuntimeVersion{}, fmt.Errorf("read %s/%s: %w", runtimeVersionDirectory, name, err)
	}
	var version RuntimeVersion
	if err := json.Unmarshal(content, &version); err != nil {
		return RuntimeVersion{}, fmt.Errorf("read %s/%s: %w", runtimeVersionDirectory, name, err)
	}
	version.Version = number
	return version, nil
}
