//go:build e2e

package e2e

import (
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"testing"

	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/runtime/schema"
)

var (
	replicaSets = schema.GroupVersionResource{Group: "apps", Version: "v1", Resource: "replicasets"}
	// The default strategy the chart sets from 3.15.0, with its comment.
	defaultStrategy = regexp.MustCompile(`(?m)^(  #[^\n]*\n)*  strategy:\n    type: RollingUpdate\n` +
		`    rollingUpdate:\n      maxSurge: 25%\n      maxUnavailable: 25%\n`)
)

// chartWithoutDefaultStrategy is the chart as 3.14.0 renders a v8 app: without the default strategy, which the fleet
// comparison shows is the only difference.
func chartWithoutDefaultStrategy(t *testing.T, root string) string {
	t.Helper()
	dir := filepath.Join(t.TempDir(), "app")
	if err := os.CopyFS(dir, os.DirFS(filepath.Join(root, "charts/app"))); err != nil {
		t.Fatalf("copy the chart: %v", err)
	}
	template := filepath.Join(dir, "templates", "deployment.yaml")
	data, err := os.ReadFile(template)
	if err != nil {
		t.Fatal(err)
	}
	without := defaultStrategy.ReplaceAll(data, nil)
	if len(without) == len(data) {
		t.Fatal("the chart has no default strategy to remove")
	}
	if err := os.WriteFile(template, without, 0o600); err != nil {
		t.Fatal(err)
	}
	return dir
}

// replicaSetsOf lists the release's ReplicaSets with their UIDs.
func (c *cluster) replicaSetsOf(t *testing.T, release string) []string {
	t.Helper()
	list, err := c.client.Resource(replicaSets).Namespace(namespace).List(t.Context(),
		metav1.ListOptions{LabelSelector: "app=" + release + "-deployment"})
	if err != nil {
		t.Fatalf("list the ReplicaSets: %v", err)
	}
	var names []string
	for _, item := range list.Items {
		names = append(names, fmt.Sprintf("%s %s", item.GetName(), item.GetUID()))
	}
	slices.Sort(names)
	return names
}

const (
	// The OCIRepository this test moves from 3.14.0 to 3.15.0, separate from the shared app-chart so the test runs
	// alongside the others.
	strategySource = "app-chart-strategy"
	strategyRing   = "strategy_test"
)

// A v8 release moves from chart 3.14.0 to 3.15.0, which sets the Deployment's default strategy, with the same pods
// and ReplicaSets. Then it moves straight to a single instance of runtime version 9 in place. Both hold for a release
// that Helm installed with server-side apply, as helm-controller does now, and for one installed client-side, as
// Helm 3 did.
func TestDefaultStrategyKeepsThePods(t *testing.T) {
	t.Parallel()
	c := connect(t)
	for name, fixture := range c.fixtures {
		fixture.App = "strategy-" + fixture.App
		c.fixtures[name] = fixture
	}
	c.proxyNamespace(t, true)
	old := c.publishChart(t, chartWithoutDefaultStrategy(t, c.root), version(t, "3.14.0"), strategyRing)
	c.followRingAs(t, strategySource, strategyRing, old)

	fixtures := []string{"fixed-replicas", "template"}
	serverSide := map[string]bool{"fixed-replicas": true, "template": false}
	names := map[string]string{}
	for _, fixture := range fixtures {
		helmRelease := c.helmRelease(t, fixture, "at22")
		fromRingAs(helmRelease, strategySource)
		spec := helmRelease.Object["spec"].(map[string]any)
		spec["install"].(map[string]any)["serverSideApply"] = serverSide[fixture]
		c.apply(t, helmReleases, helmRelease)
		name := helmRelease.GetName()
		names[fixture] = name
		t.Cleanup(func() { c.uninstall(t, name) })
	}
	before := map[string][]string{}
	sets := map[string][]string{}
	// template uses an HPA with minReplicas 2; wait until the HPA has scaled it up before snapshotting pods so the
	// scale-up doesn't race with the 3.15.0 upgrade check.
	wantReplicas := map[string]int64{"fixed-replicas": 1, "template": 2}
	for _, fixture := range fixtures {
		release := c.release(fixture)
		c.waitForRelease(t, names[fixture], old.installedVersion())
		c.waitForReplicas(t, release, wantReplicas[fixture])
		before[fixture] = c.objects(t, release)
		sets[fixture] = c.replicaSetsOf(t, release)
	}

	chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.15.0"), strategyRing)
	c.followRingAs(t, strategySource, strategyRing, chart)
	for _, fixture := range fixtures {
		release := c.release(fixture)
		name := names[fixture]
		t.Run(fmt.Sprintf("%s, server-side %v", fixture, serverSide[fixture]), func(t *testing.T) {
			t.Parallel()
			c.waitForRelease(t, name, chart.installedVersion())
			c.waitForPods(t, release)
			gone, added := difference(before[fixture], c.objects(t, release))
			if len(gone)+len(added) > 0 {
				t.Errorf("3.15.0 replaced %v with %v", gone, added)
			}
			if after := c.replicaSetsOf(t, release); !slices.Equal(after, sets[fixture]) {
				t.Errorf("3.15.0 changed the ReplicaSets from %v to %v", sets[fixture], after)
			}

			c.runtimeVersion9(t, release)
			v8 := c.objects(t, release)
			single := c.withSpec(t, fixture, "at22", singleInstance)
			fromRingAs(single, strategySource)
			c.apply(t, helmReleases, single)
			c.waitForRevision(t, name, 3)
			c.waitForPods(t, release)
			c.isSingleInstance(t, release)
			// A single instance has no autoscaler and no PodDisruptionBudget.
			gone, added = difference(v8, c.objects(t, release))
			for _, object := range append(gone, added...) {
				if !strings.HasPrefix(object, "Pod/") && !strings.HasPrefix(object, "HorizontalPodAutoscaler/") &&
					!strings.HasPrefix(object, "PodDisruptionBudget/") {
					t.Errorf("v8 to a single instance changed %s", object)
				}
			}
		})
	}
}
