package appcontract

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"slices"
	"strings"
	"sync"

	"github.com/santhosh-tekuri/jsonschema/v6"
	"go.yaml.in/yaml/v3"
	"golang.org/x/text/language"
	"golang.org/x/text/message"
)

var (
	errEmpty            = errors.New("the file is empty")
	errSeveralDocuments = errors.New("the file holds more than one YAML document")
)

// AppFilePath is where deployment/app.yaml is in the app's repository.
const AppFilePath = "deployment/app.yaml"

// App is deployment/app.yaml.
type App struct {
	Spec       Spec   `json:"spec"`
	APIVersion string `json:"apiVersion"`
	Kind       string `json:"kind"`
}

// Spec is what the app needs.
type Spec struct {
	Fields

	RuntimeVersion *int              `json:"runtimeVersion,omitempty"`
	Environments   map[string]Fields `json:"environments,omitempty"`
}

// Fields are the fields an environment can set.
type Fields struct {
	Scaling   *Scaling   `json:"scaling,omitempty"`
	Resources *Resources `json:"resources,omitempty"`
	Secrets   *Secrets   `json:"secrets,omitempty"`
}

// Scaling is a fixed number of replicas, or autoscaling.
type Scaling struct {
	Replicas    *int         `json:"replicas,omitempty"`
	Autoscaling *Autoscaling `json:"autoscaling,omitempty"`
}

// Autoscaling scales between Min and Max replicas.
type Autoscaling struct {
	CPUUtilization *int `json:"cpuUtilization,omitempty"`
	Min            int  `json:"min"`
	Max            int  `json:"max"`
}

// Resources are the app's requests and limits.
type Resources struct {
	Requests *CPUAndMemory `json:"requests,omitempty"`
	Limits   *CPUAndMemory `json:"limits,omitempty"`
}

// CPUAndMemory holds Kubernetes quantities.
type CPUAndMemory struct {
	CPU    Quantity `json:"cpu,omitempty"`
	Memory Quantity `json:"memory,omitempty"`
}

// Quantity is a Kubernetes quantity, such as 500m or 1Gi. The file may write a CPU quantity as a number.
type Quantity string

// UnmarshalJSON reads a string or a number.
func (q *Quantity) UnmarshalJSON(data []byte) error {
	var text string
	if err := json.Unmarshal(data, &text); err == nil {
		*q = Quantity(text)
		return nil
	}
	var number json.Number
	if err := json.Unmarshal(data, &number); err != nil {
		return fmt.Errorf("a quantity is a string or a number: %w", err)
	}
	*q = Quantity(number.String())
	return nil
}

// Secrets says which shared secrets the app reads.
type Secrets struct {
	All   *bool    `json:"all,omitempty"`
	Names []string `json:"names,omitempty"`
}

// InvalidAppError lists what makes deployment/app.yaml invalid, each with where in the file it is.
type InvalidAppError struct {
	Problems []string
}

func (e *InvalidAppError) Error() string {
	return AppFilePath + " is not valid:\n  " + strings.Join(e.Problems, "\n  ")
}

const (
	appSchemaID      = "https://altinn.studio/schemas/app.schema.json"
	contractSchemaID = "https://altinn.studio/schemas/app-contract.schema.json"
)

var appSchema = sync.OnceValues(func() (*jsonschema.Schema, error) {
	return compile(appSchemaID, map[string][]byte{appSchemaID: appSchemaJSON})
})

// ParseApp reads deployment/app.yaml as YAML 1.2, and checks it against app.schema.json and the rules a schema
// cannot hold. A YAML 1.1 parser, such as sigs.k8s.io/yaml, reads some values differently.
func ParseApp(content []byte) (App, error) {
	document, err := decodeYAML(content)
	if err != nil {
		return App{}, &InvalidAppError{Problems: []string{err.Error()}}
	}

	schema, err := appSchema()
	if err != nil {
		return App{}, err
	}
	if err := schema.Validate(document); err != nil {
		var validation *jsonschema.ValidationError
		if !errors.As(err, &validation) {
			return App{}, fmt.Errorf("validate %s: %w", AppFilePath, err)
		}
		return App{}, &InvalidAppError{Problems: schemaProblems(validation)}
	}

	var app App
	if err := remarshal(document, &app); err != nil {
		return App{}, fmt.Errorf("read %s: %w", AppFilePath, err)
	}
	if problems := app.scalingProblems(); len(problems) > 0 {
		return App{}, &InvalidAppError{Problems: problems}
	}
	return app, nil
}

// ForEnvironment returns the fields for an environment. A field the environment sets replaces the field as a whole.
func (s Spec) ForEnvironment(environment string) Fields {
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

// A schema cannot compare two values.
func (a App) scalingProblems() []string {
	var problems []string
	check := func(path string, fields Fields) {
		if fields.Scaling == nil || fields.Scaling.Autoscaling == nil {
			return
		}
		if autoscaling := fields.Scaling.Autoscaling; autoscaling.Min > autoscaling.Max {
			problems = append(problems, fmt.Sprintf(
				"%s/scaling/autoscaling: min is %d, which is more than max, %d.",
				path,
				autoscaling.Min,
				autoscaling.Max,
			))
		}
	}
	check("/spec", a.Spec.Fields)
	for name, fields := range a.Spec.Environments {
		check("/spec/environments/"+name, fields)
	}
	return problems
}

// decodeYAML returns the one YAML document in content, as the JSON values the schema validates.
func decodeYAML(content []byte) (any, error) {
	decoder := yaml.NewDecoder(bytes.NewReader(content))
	var document any
	if err := decoder.Decode(&document); err != nil {
		if errors.Is(err, io.EOF) {
			return nil, errEmpty
		}
		return nil, fmt.Errorf("read YAML: %w", err)
	}
	var next any
	if err := decoder.Decode(&next); !errors.Is(err, io.EOF) {
		return nil, errSeveralDocuments
	}

	encoded, err := json.Marshal(document)
	if err != nil {
		return nil, fmt.Errorf("the file is not JSON data: %w", err)
	}
	document, err = jsonschema.UnmarshalJSON(bytes.NewReader(encoded))
	if err != nil {
		return nil, fmt.Errorf("read JSON: %w", err)
	}
	return document, nil
}

// The most specific cause of each error, since a parent such as allOf only says that a part failed.
func schemaProblems(err *jsonschema.ValidationError) []string {
	printer := message.NewPrinter(language.English)
	var problems []string
	var walk func(*jsonschema.ValidationError)
	walk = func(cause *jsonschema.ValidationError) {
		if len(cause.Causes) > 0 {
			for _, child := range cause.Causes {
				walk(child)
			}
			return
		}
		location := "/" + strings.Join(cause.InstanceLocation, "/")
		problem := location + ": " + cause.ErrorKind.LocalizedString(printer)
		if !slices.Contains(problems, problem) {
			problems = append(problems, problem)
		}
	}
	walk(err)
	return problems
}

func remarshal(document any, target any) error {
	encoded, err := json.Marshal(document)
	if err != nil {
		return fmt.Errorf("write JSON: %w", err)
	}
	decoder := json.NewDecoder(bytes.NewReader(encoded))
	decoder.UseNumber()
	if err := decoder.Decode(target); err != nil {
		return fmt.Errorf("read JSON: %w", err)
	}
	return nil
}

func compile(name string, resources map[string][]byte) (*jsonschema.Schema, error) {
	compiler := jsonschema.NewCompiler()
	for resource, content := range resources {
		document, err := jsonschema.UnmarshalJSON(bytes.NewReader(content))
		if err != nil {
			return nil, fmt.Errorf("read %s: %w", resource, err)
		}
		if err := compiler.AddResource(resource, document); err != nil {
			return nil, fmt.Errorf("add %s: %w", resource, err)
		}
	}
	schema, err := compiler.Compile(name)
	if err != nil {
		return nil, fmt.Errorf("compile %s: %w", name, err)
	}
	return schema, nil
}
