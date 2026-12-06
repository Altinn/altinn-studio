package app

import (
	"encoding/json"
	"errors"
	"fmt"
	"sort"
	"strconv"
	"strings"
)

const runtimeVersionDirectory = "runtime-versions"

var errUnknownPort = errors.New("no port has the name")

// Contract is the contract between an app and the runtime: app-contract.json and the files of runtime-versions in
// src/common/app-contract. It has the parts that Go components use. Altinn.Studio.Common reads all of it and refuses
// what it does not know, so its tests check the files.
type Contract struct {
	ImageLabels     ImageLabels      `json:"imageLabels"`
	FormsApp        FormsApp         `json:"formsApp"`
	RuntimeVersions []RuntimeVersion `json:"-"`
}

// ImageLabels names the labels that record a release on its image.
type ImageLabels struct {
	RuntimeVersion         string `json:"runtimeVersion"`
	FormsAppLibraryVersion string `json:"formsAppLibraryVersion"`
	AppSpec                string `json:"appSpec"`
}

// FormsApp is what the contract says about forms apps.
type FormsApp struct {
	RuntimeVersions []FormsAppRuntimeVersion `json:"runtimeVersions"`
}

// FormsAppRuntimeVersion is the runtime version that a range of versions of the forms app library implies.
type FormsAppRuntimeVersion struct {
	LibraryVersions VersionRange `json:"libraryVersions"`
	RuntimeVersion  int          `json:"runtimeVersion"`
}

// VersionRange is the versions from From, inclusive, to Before, exclusive.
type VersionRange struct {
	From   string `json:"from"`
	Before string `json:"before"`
}

// RuntimeVersion is what the runtime gives a deploy of a runtime version.
type RuntimeVersion struct {
	RuntimeDirectory RuntimeDirectory `json:"runtimeDirectory"`
	Health           HealthChecks     `json:"health"`
	Ports            []Port           `json:"ports"`
	Routes           []Route          `json:"routes"`
	StartupValues    []StartupValue   `json:"startupValues"`
	Version          int              `json:"-"`
}

// Port is a port the app listens on. Only apps and services in the runtime reach it, unless a Route leads to it: a
// port is public only through a route.
type Port struct {
	Name   string `json:"name"`
	Number int    `json:"port"`
}

// Route is a public path, with {org} and {app} in it, that leads to the port with the name Port. The app gets the
// requests with the path as it is.
type Route struct {
	Path string `json:"path"`
	Port string `json:"port"`
}

// HealthChecks is how the runtime checks the app's health. It waits for Startup to pass before it starts the other
// checks, sends the app traffic only while Readiness passes, and restarts the app when Liveness fails.
type HealthChecks struct {
	Startup   HealthCheck `json:"startup"`
	Readiness HealthCheck `json:"readiness"`
	Liveness  HealthCheck `json:"liveness"`
}

// HealthCheck is a request to Path on the port with the name Port, which passes when the app answers with success.
type HealthCheck struct {
	Port string `json:"port"`
	Path string `json:"path"`
}

// StartupValue is an environment variable the runtime sets, in the order the runtime sets them.
type StartupValue struct {
	Name     string      `json:"name"`
	Deployed ValueSource `json:"deployed"`
}

// ValueSource is where a startup value comes from in a deploy. One field is set. A template has the placeholders
// {org}, {app}, {appVersion}, {runtimeVersion}, {environment} for the environment's name as deployment/app.yaml names
// it, such as production or tt02, and $(NAME) for a startup value set before it.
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
	Name  string        `json:"name"`
	Files []RuntimeFile `json:"files"`
}

// RuntimeFile is a file the runtime writes into a subdirectory.
type RuntimeFile struct {
	Name     string `json:"name"`
	Optional bool   `json:"optional,omitempty"`
}

// ParseContract reads a contract from app-contract.json and the files of runtime-versions by their names, such as
// 9.json. A host loads them, such as from altinn.studio/app-contract.
func ParseContract(contract []byte, runtimeVersionFiles map[string][]byte) (Contract, error) {
	var parsed Contract
	if err := json.Unmarshal(contract, &parsed); err != nil {
		return Contract{}, fmt.Errorf("read app-contract.json: %w", err)
	}
	for name, content := range runtimeVersionFiles {
		version, err := parseRuntimeVersion(name, content)
		if err != nil {
			return Contract{}, err
		}
		parsed.RuntimeVersions = append(parsed.RuntimeVersions, version)
	}
	sort.Slice(parsed.RuntimeVersions, func(i, j int) bool {
		return parsed.RuntimeVersions[i].Version < parsed.RuntimeVersions[j].Version
	})
	return parsed, nil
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

func parseRuntimeVersion(name string, content []byte) (RuntimeVersion, error) {
	number, err := strconv.Atoi(strings.TrimSuffix(name, ".json"))
	if err != nil {
		return RuntimeVersion{}, fmt.Errorf(
			"%s/%s is not named for a runtime version: %w", runtimeVersionDirectory, name, err,
		)
	}
	var version RuntimeVersion
	if err := json.Unmarshal(content, &version); err != nil {
		return RuntimeVersion{}, fmt.Errorf("read %s/%s: %w", runtimeVersionDirectory, name, err)
	}
	version.Version = number
	if err := version.checkPortNames(); err != nil {
		return RuntimeVersion{}, fmt.Errorf("read %s/%s: %w", runtimeVersionDirectory, name, err)
	}
	return version, nil
}

// A route or a health check that names no port would lead nowhere.
func (v RuntimeVersion) checkPortNames() error {
	names := map[string]bool{}
	for _, port := range v.Ports {
		names[port.Name] = true
	}
	used := make([]string, 0, 3+len(v.Routes))
	used = append(used, v.Health.Startup.Port, v.Health.Readiness.Port, v.Health.Liveness.Port)
	for _, route := range v.Routes {
		used = append(used, route.Port)
	}
	for _, name := range used {
		if !names[name] {
			return fmt.Errorf("%w: %q", errUnknownPort, name)
		}
	}
	return nil
}
