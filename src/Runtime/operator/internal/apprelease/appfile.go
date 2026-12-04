package apprelease

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"

	"github.com/santhosh-tekuri/jsonschema/v6"
	"go.yaml.in/yaml/v3"
)

// AppFile is deployment/app.yaml: what the app tells the runtime it needs.
type AppFile struct {
	Spec       AppFileSpec `json:"spec,omitzero"`
	APIVersion string      `json:"apiVersion"`
	Kind       string      `json:"kind"`
}

// AppFileSpec holds the fields for every environment, and in Environments the fields that replace them in one.
type AppFileSpec struct {
	Fields

	RuntimeVersion *int              `json:"runtimeVersion,omitempty"`
	Environments   map[string]Fields `json:"environments,omitempty"`
}

// Fields are what an app can set, for every environment or for one.
type Fields struct {
	Scaling   *Scaling   `json:"scaling,omitempty"`
	Resources *Resources `json:"resources,omitempty"`
	Secrets   *Secrets   `json:"secrets,omitempty"`
}

// Scaling is a fixed number of replicas or autoscaling, never both.
type Scaling struct {
	Replicas    *int         `json:"replicas,omitempty"`
	Autoscaling *Autoscaling `json:"autoscaling,omitempty"`
}

type Autoscaling struct {
	CPUUtilization *int `json:"cpuUtilization,omitempty"`
	Min            int  `json:"min"`
	Max            int  `json:"max"`
}

type Resources struct {
	Requests *CPUAndMemory `json:"requests,omitempty"`
	Limits   *CPUAndMemory `json:"limits,omitempty"`
}

type CPUAndMemory struct {
	CPU    CPU    `json:"cpu,omitempty"`
	Memory string `json:"memory,omitempty"`
}

// CPU is a Kubernetes quantity, which app.yaml can write as a number of cores, such as 0.5.
type CPU string

func (c *CPU) UnmarshalJSON(data []byte) error {
	var number json.Number
	if err := json.Unmarshal(data, &number); err == nil {
		*c = CPU(number.String())
		return nil
	}
	var text string
	if err := json.Unmarshal(data, &text); err != nil {
		return fmt.Errorf("cpu must be a number or a string: %w", err)
	}
	*c = CPU(text)
	return nil
}

// Secrets are the shared secrets in the service owner's vault that the app reads, besides its own.
type Secrets struct {
	All   *bool    `json:"all,omitempty"`
	Names []string `json:"names,omitempty"`
}

var errInvalidAppFile = errors.New("deployment/app.yaml is invalid")

// ParseAppFile reads deployment/app.yaml and checks it against the contract's schema, and what the schema cannot
// say. Like the schema, it rejects a field it does not know.
func (c *Contract) ParseAppFile(data []byte) (*AppFile, error) {
	decoder := yaml.NewDecoder(bytes.NewReader(data))
	var document any
	if err := decoder.Decode(&document); err != nil {
		if errors.Is(err, io.EOF) {
			return nil, fmt.Errorf("%w: the file is empty", errInvalidAppFile)
		}
		return nil, fmt.Errorf("%w: %w", errInvalidAppFile, err)
	}
	var next any
	if err := decoder.Decode(&next); !errors.Is(err, io.EOF) {
		return nil, fmt.Errorf("%w: the file must hold one YAML document", errInvalidAppFile)
	}

	// The schema validates JSON values, so the document goes through JSON first.
	asJSON, err := json.Marshal(document)
	if err != nil {
		return nil, fmt.Errorf("%w: %w", errInvalidAppFile, err)
	}
	instance, err := jsonschema.UnmarshalJSON(bytes.NewReader(asJSON))
	if err != nil {
		return nil, fmt.Errorf("%w: %w", errInvalidAppFile, err)
	}
	if err := c.appSchema.Validate(instance); err != nil {
		return nil, fmt.Errorf("%w: %w", errInvalidAppFile, err)
	}

	var file AppFile
	if err := json.Unmarshal(asJSON, &file); err != nil {
		return nil, fmt.Errorf("%w: %w", errInvalidAppFile, err)
	}
	if err := file.Spec.check("spec"); err != nil {
		return nil, err
	}
	for name, fields := range file.Spec.Environments {
		if err := fields.check("spec.environments." + name); err != nil {
			return nil, err
		}
	}
	return &file, nil
}

func (f Fields) check(path string) error {
	if f.Scaling != nil && f.Scaling.Autoscaling != nil && f.Scaling.Autoscaling.Min > f.Scaling.Autoscaling.Max {
		return fmt.Errorf(
			"%w: %s.scaling.autoscaling.min (%d) is above max (%d)",
			errInvalidAppFile, path, f.Scaling.Autoscaling.Min, f.Scaling.Autoscaling.Max,
		)
	}
	return nil
}

// ForEnvironment gives the fields that apply in an environment: a field the environment sets replaces the same field
// for every environment as a whole.
func (s AppFileSpec) ForEnvironment(environment string) Fields {
	fields := s.Fields
	override, ok := s.Environments[environment]
	if !ok {
		return fields
	}
	if override.Scaling != nil {
		fields.Scaling = override.Scaling
	}
	if override.Resources != nil {
		fields.Resources = override.Resources
	}
	if override.Secrets != nil {
		fields.Secrets = override.Secrets
	}
	return fields
}

func (c CPU) String() string { return string(c) }
