// Package charttest renders the fixtures the way a deploy to each of their environments does, and compares the output
// with snapshots in _snapshots. A change to the chart or to deploy-app.yaml shows up as a change to them. Outside CI
// the tests write the snapshots, and in CI a different snapshot fails.
package charttest

import (
	"path/filepath"
	"testing"

	"altinn.studio/common/snapshot"

	"altinn.studio/app-chart/test/deploy"
)

func setup(t *testing.T) (string, *deploy.Pipeline, []deploy.Fixture) {
	t.Helper()
	root, err := deploy.RepositoryRoot()
	if err != nil {
		t.Fatal(err)
	}
	pipeline, err := deploy.LoadPipeline(filepath.Join(root, "src/App/azure-pipelines/deploy-app.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	fixtures, err := deploy.Fixtures("fixtures")
	if err != nil {
		t.Fatal(err)
	}
	return filepath.Join(root, "charts/app"), pipeline, fixtures
}

func TestFixtures(t *testing.T) {
	chart, pipeline, fixtures := setup(t)
	for _, fixture := range fixtures {
		for _, environment := range fixture.Environments {
			t.Run(fixture.Name+"/"+environment, func(t *testing.T) {
				helmRelease, err := pipeline.BuildHelmRelease(fixture.In(environment))
				if err != nil {
					t.Fatal(err)
				}
				fixture.WithSetupValues(helmRelease)
				manifests, err := deploy.Render(chart, helmRelease)
				if err != nil {
					t.Fatal(err)
				}
				snapshot.Match(t, manifests, "", "yaml")
			})
		}
	}
}

// The HelmRelease itself, with its name, labels, chart and remediation, which the gateway, Designer and undeploy rely
// on. Only the template's, since the values are in TestFixtures.
func TestHelmReleaseOfADeploy(t *testing.T) {
	_, pipeline, fixtures := setup(t)
	for _, fixture := range fixtures {
		if fixture.Name != "template" {
			continue
		}
		helmRelease, err := pipeline.BuildHelmRelease(fixture.In("tt02"))
		if err != nil {
			t.Fatal(err)
		}
		snapshot.MatchJSON(t, helmRelease, "")
	}
}
