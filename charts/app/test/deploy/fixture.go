package deploy

import (
	"fmt"
	"os"
	"path/filepath"

	"sigs.k8s.io/yaml"
)

// Fixture is a made-up app in charts/app/test/fixtures, with the environments to deploy it to.
type Fixture struct {
	Dir          string   `json:"-"`
	Name         string   `json:"-"`
	Org          string   `json:"org"`
	App          string   `json:"app"`
	Environments []string `json:"environments"`
	// SetupValues stand for what a setup adds to the deploy's values.
	SetupValues map[string]any `json:"setupValues"`
	// ImageLabels are the release image's labels. The renderer writes the HelmRelease of a release whose labels have a
	// runtime version.
	ImageLabels map[string]string `json:"imageLabels"`
	// ServiceOwnerHostNames are the deploy's other names of each service owner, as the renderer reads them.
	ServiceOwnerHostNames string `json:"serviceOwnerHostNames"`
}

// Fixtures reads every fixture in dir, in name order.
func Fixtures(dir string) ([]Fixture, error) {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return nil, fmt.Errorf("read %s: %w", dir, err)
	}
	fixtures := make([]Fixture, 0, len(entries))
	for _, entry := range entries {
		if !entry.IsDir() {
			continue
		}
		fixtureDir := filepath.Join(dir, entry.Name())
		data, err := os.ReadFile(filepath.Join(fixtureDir, "case.yaml"))
		if err != nil {
			return nil, fmt.Errorf("read the fixture %s: %w", entry.Name(), err)
		}
		fixture := Fixture{Dir: fixtureDir, Name: entry.Name()}
		if err := yaml.Unmarshal(data, &fixture); err != nil {
			return nil, fmt.Errorf("parse the fixture %s: %w", entry.Name(), err)
		}
		fixtures = append(fixtures, fixture)
	}
	return fixtures, nil
}

// In is the fixture deployed to an environment.
func (f Fixture) In(environment string) App {
	return App{
		Dir: f.Dir, Org: f.Org, Name: f.App, Environment: environment, ImageLabels: f.ImageLabels,
		ServiceOwnerHostNames: f.ServiceOwnerHostNames,
	}
}

// WithSetupValues merges the fixture's setup values into a HelmRelease's values, as Helm merges values: a map merges
// into a map, and anything else replaces.
func (f Fixture) WithSetupValues(helmRelease map[string]any) {
	spec, _ := helmRelease["spec"].(map[string]any)
	values, _ := spec["values"].(map[string]any)
	if values == nil {
		values = map[string]any{}
	}
	spec["values"] = merge(values, f.SetupValues)
}

func merge(target, source map[string]any) map[string]any {
	for key, value := range source {
		targetMap, targetIsMap := target[key].(map[string]any)
		sourceMap, sourceIsMap := value.(map[string]any)
		if targetIsMap && sourceIsMap {
			target[key] = merge(targetMap, sourceMap)
		} else {
			target[key] = value
		}
	}
	return target
}

// HelmRelease is the HelmRelease a deploy of the fixture to the environment writes, with its setup values.
func (f Fixture) HelmRelease(pipeline *Pipeline, environment string) (map[string]any, error) {
	var helmRelease map[string]any
	var err error
	if len(f.ImageLabels) > 0 {
		helmRelease, err = BuildRuntimeHelmRelease(f.In(environment))
	} else {
		helmRelease, err = pipeline.BuildHelmRelease(f.In(environment))
	}
	if err != nil {
		return nil, err
	}
	f.WithSetupValues(helmRelease)
	return helmRelease, nil
}
