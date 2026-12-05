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
	return App{Dir: f.Dir, Org: f.Org, Name: f.App, Environment: environment}
}
