// Package apprelease turns a deploy of an app with a runtime version into the app's HelmRelease, as the contract in
// src/common/app-contract says. The deploy pipeline runs it through cmd/apprelease. The runtime operator will run it
// when it takes over deploys, and reads the App spec it puts on the HelmRelease.
package apprelease

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"strconv"

	"github.com/santhosh-tekuri/jsonschema/v6"
)

var (
	errNoImageLabels         = errors.New("the contract names no image labels")
	errInvalidRuntimeVersion = errors.New("invalid runtime version")
)

// Contract is the part of src/common/app-contract that the deploy reads.
type Contract struct {
	appSchema   *jsonschema.Schema
	ImageLabels struct {
		RuntimeVersion struct {
			Name string `json:"name"`
		} `json:"runtimeVersion"`
		AltinnAppVersion struct {
			Name string `json:"name"`
		} `json:"altinnAppVersion"`
	} `json:"imageLabels"`
	RuntimeVersions []struct {
		Version int `json:"version"`
	} `json:"runtimeVersions"`
}

// LoadContract reads the contract file and the schema of deployment/app.yaml from the contract's directory.
func LoadContract(dir string) (*Contract, error) {
	files := os.DirFS(dir)
	data, err := fs.ReadFile(files, "app-contract.json")
	if err != nil {
		return nil, fmt.Errorf("read the contract: %w", err)
	}
	var contract Contract
	if err = json.Unmarshal(data, &contract); err != nil {
		return nil, fmt.Errorf("parse the contract: %w", err)
	}
	if contract.ImageLabels.RuntimeVersion.Name == "" || contract.ImageLabels.AltinnAppVersion.Name == "" {
		return nil, errNoImageLabels
	}

	schema, err := fs.ReadFile(files, "app.schema.json")
	if err != nil {
		return nil, fmt.Errorf("read the schema of deployment/app.yaml: %w", err)
	}
	schemaDoc, err := jsonschema.UnmarshalJSON(bytes.NewReader(schema))
	if err != nil {
		return nil, fmt.Errorf("parse the schema of deployment/app.yaml: %w", err)
	}
	compiler := jsonschema.NewCompiler()
	if err = compiler.AddResource("app.schema.json", schemaDoc); err != nil {
		return nil, fmt.Errorf("load the schema of deployment/app.yaml: %w", err)
	}
	compiler.AssertFormat()
	contract.appSchema, err = compiler.Compile("app.schema.json")
	if err != nil {
		return nil, fmt.Errorf("compile the schema of deployment/app.yaml: %w", err)
	}
	return &contract, nil
}

// ImageVersions are what the build recorded on the app's image.
type ImageVersions struct {
	AltinnAppVersion string
	// RuntimeVersion is 0 for an image without the label, which gets the legacy setup.
	RuntimeVersion int
}

// FromImageLabels reads the runtime version and the Altinn.App version from an image's labels. It fails for a
// runtime version the runtime does not serve, rather than give the app a setup it was not built for.
func (c *Contract) FromImageLabels(labels map[string]string) (ImageVersions, error) {
	versions := ImageVersions{AltinnAppVersion: labels[c.ImageLabels.AltinnAppVersion.Name]}
	value := labels[c.ImageLabels.RuntimeVersion.Name]
	if value == "" {
		return versions, nil
	}
	version, err := strconv.Atoi(value)
	if err != nil {
		return versions, fmt.Errorf(
			"%w: label %s is %q", errInvalidRuntimeVersion, c.ImageLabels.RuntimeVersion.Name, value,
		)
	}
	if !c.serves(version) {
		return versions, fmt.Errorf("%w: the runtime does not serve %d", errInvalidRuntimeVersion, version)
	}
	versions.RuntimeVersion = version
	return versions, nil
}

func (c *Contract) serves(version int) bool {
	for _, runtimeVersion := range c.RuntimeVersions {
		if runtimeVersion.Version == version {
			return true
		}
	}
	return false
}
