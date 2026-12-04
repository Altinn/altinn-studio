// Package appcontract reads the contract between an app and the runtime, from the files beside it.
package appcontract

import (
	"bytes"
	_ "embed"
	"encoding/json"
	"fmt"
)

var (
	//go:embed app-contract.json
	contractJSON []byte

	//go:embed app-contract.schema.json
	contractSchemaJSON []byte

	//go:embed app.schema.json
	appSchemaJSON []byte
)

// Contract is app-contract.json.
type Contract struct {
	StartupValues      map[string]StartupValue `json:"startupValues"`
	Schema             string                  `json:"$schema"`
	ImageLabels        ImageLabels             `json:"imageLabels"`
	RuntimeVersions    []RuntimeVersion        `json:"runtimeVersions"`
	RuntimeDirectory   RuntimeDirectory        `json:"runtimeDirectory"`
	ConfigurationOrder []ConfigurationSource   `json:"configurationOrder"`
}

// ImageLabels names the labels the build writes on an app's image.
type ImageLabels struct {
	RuntimeVersion   Label `json:"runtimeVersion"`
	AltinnAppVersion Label `json:"altinnAppVersion"`
}

// Label is an image label.
type Label struct {
	Name        string `json:"name"`
	Description string `json:"description"`
}

// RuntimeVersion is a runtime version and the setup the runtime gives its deploys.
type RuntimeVersion struct {
	AltinnAppVersions VersionRange `json:"altinnAppVersions"`
	Pod               Pod          `json:"pod"`
	Setup             Setup        `json:"setup"`
	Version           int          `json:"version"`
}

// VersionRange is the Altinn.App versions from From, inclusive, to Before, exclusive.
type VersionRange struct {
	From   string `json:"from"`
	Before string `json:"before"`
}

// Pod is what the app has to agree with in the pod around it.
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

// Setup is what the runtime gives a deploy of a runtime version.
type Setup struct {
	DeploymentFile     string     `json:"deploymentFile"`
	StartupValues      []string   `json:"startupValues"`
	RuntimeDirectory   []string   `json:"runtimeDirectory"`
	Withheld           []Withheld `json:"withheld"`
	DataProtectionKeys bool       `json:"dataProtectionKeys"`
}

// Withheld is something legacy apps get that a setup does not.
type Withheld struct {
	Name        string `json:"name"`
	Description string `json:"description"`
}

// StartupValue is an environment variable the runtime may set.
type StartupValue struct {
	Description string      `json:"description"`
	Deployed    ValueSource `json:"deployed"`
	LocalRun    ValueSource `json:"localRun"`
	PerApp      bool        `json:"perApp"`
}

// ValueSource says what a startup value is. One of Value, ByEnvironment, Format, Attributes or Description is set.
type ValueSource struct {
	ByEnvironment map[string]string `json:"byEnvironment,omitempty"`
	Attributes    map[string]string `json:"attributes,omitempty"`
	Value         string            `json:"value,omitempty"`
	Otherwise     string            `json:"otherwise,omitempty"`
	Format        string            `json:"format,omitempty"`
	Description   string            `json:"description,omitempty"`
	Optional      bool              `json:"optional,omitempty"`
}

// RuntimeDirectory is the runtime directory's subdirectories.
type RuntimeDirectory struct {
	RuntimeConfiguration Subdirectory `json:"runtimeConfiguration"`
	AppSecrets           Subdirectory `json:"appSecrets"`
	ProvisionedSecrets   Subdirectory `json:"provisionedSecrets"`
}

// Subdirectory is a subdirectory of the runtime directory.
type Subdirectory struct {
	Name        string `json:"name"`
	Description string `json:"description"`
	Loading     string `json:"loading"`
	Files       []File `json:"files"`
}

// File is a file the runtime writes into a subdirectory.
type File struct {
	Name        string `json:"name"`
	Description string `json:"description"`
	Section     string `json:"section,omitempty"`
	Optional    bool   `json:"optional"`
}

// ConfigurationSource is a source of the app's configuration.
type ConfigurationSource struct {
	Source      string `json:"source"`
	Description string `json:"description"`
}

// Load reads the contract this package was built with.
func Load() (Contract, error) {
	var contract Contract
	decoder := json.NewDecoder(bytes.NewReader(contractJSON))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(&contract); err != nil {
		return Contract{}, fmt.Errorf("read app-contract.json: %w", err)
	}
	return contract, nil
}

// RuntimeVersion returns the runtime version with the number, if the contract has it.
func (c Contract) RuntimeVersion(number int) (RuntimeVersion, bool) {
	for _, version := range c.RuntimeVersions {
		if version.Version == number {
			return version, true
		}
	}
	return RuntimeVersion{}, false
}
