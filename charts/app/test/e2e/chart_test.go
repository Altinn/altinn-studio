//go:build e2e

package e2e

import (
	"crypto/rand"
	"encoding/hex"
	"path/filepath"
	"strings"
	"testing"
)

// version gives each push of the chart its own version, as the publish workflow does with the commit.
func version(t *testing.T, base string) string {
	t.Helper()
	suffix := make([]byte, 5)
	if _, err := rand.Read(suffix); err != nil {
		t.Fatal(err)
	}
	return base + "+" + hex.EncodeToString(suffix)
}

// An app installs from the chart that its ring's tag points at.
func TestInstallFromTheRingsChart(t *testing.T) {
	c := connect(t)
	chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.15.0"), "at_ring1")
	c.followRing(t, "at_ring1", chart)

	helmRelease := c.helmRelease(t, "template", "at22")
	fromRing(helmRelease)
	c.apply(t, helmReleases, helmRelease)
	t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })

	c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
	c.waitForPods(t, "ttd-template-app")
}

// An app that runs chart 3.13.0 from charts.altinn.studio, as every app does today, moves to the ring's chart as a
// Helm upgrade. The chart adds the app's own ServiceAccount, and a PodDisruptionBudget when the app can run more than
// one replica, and the pods roll to run as the ServiceAccount. Nothing else is replaced.
func TestMoveToTheRingsChartInPlace(t *testing.T) {
	c := connect(t)
	c.legacySource(t)
	chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.15.0"), "at_ring1")
	c.followRing(t, "at_ring1", chart)

	for fixture, release := range map[string]string{
		"fixed-replicas": "ttd-fixed-replicas",
		"template":       "ttd-template-app",
	} {
		t.Run(fixture, func(t *testing.T) {
			helmRelease := c.helmRelease(t, fixture, "at22")
			fromLegacySource(helmRelease)
			c.apply(t, helmReleases, helmRelease)
			t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
			c.waitForRelease(t, helmRelease.GetName(), "3.13.0")
			c.waitForPods(t, release)
			before := c.objects(t, release)
			if !containsKind(before, "Deployment/") || !containsKind(before, "Pod/") {
				t.Fatalf("the release's Deployment and pods are not listed: %v", before)
			}

			fromRing(helmRelease)
			c.apply(t, helmReleases, helmRelease)
			history := c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.waitForPods(t, release)
			gone, added := difference(before, c.objects(t, release))

			for _, object := range gone {
				if !strings.HasPrefix(object, "Pod/") {
					t.Errorf("replaced: %s", object)
				}
			}
			want := map[string]bool{"ServiceAccount/" + release + "-deployment": true}
			if fixture == "template" {
				want["PodDisruptionBudget/"+release+"-deployment"] = true
			}
			for _, object := range added {
				name, _, _ := strings.Cut(object, " ")
				if !strings.HasPrefix(object, "Pod/") && !want[name] {
					t.Errorf("unexpected: %s", object)
				}
				delete(want, name)
			}
			for name := range want {
				t.Errorf("missing: %s", name)
			}
			if len(history) < 2 || history[0]["status"] != "deployed" || history[1]["chartVersion"] != "3.13.0" {
				t.Errorf("not an upgrade from 3.13.0: %v", history)
			}
		})
	}
}

func containsKind(objects []string, prefix string) bool {
	for _, object := range objects {
		if strings.HasPrefix(object, prefix) {
			return true
		}
	}
	return false
}
