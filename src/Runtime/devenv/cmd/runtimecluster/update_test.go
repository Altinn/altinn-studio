package main

import (
	"context"
	"errors"
	"maps"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"altinn.studio/devenv/pkg/runtimecluster"
)

const (
	releaseConfig = `{
  "linkerd": {"at_ring1": "2.16.0", "prod_ring2": "2.15.1"},
  "traefik": {"at_ring1": "3.10.1", "prod_ring2": "3.10.1"},
  "container-runtime-aks-config": {"at_ring1": "0.8.0", "prod_ring2": "0.7.1"}
}`
	linkerdRelease = `apiVersion: helm.toolkit.fluxcd.io/v2
kind: HelmRelease
metadata:
  name: linkerd-crds
spec:
  chart:
    spec:
      chart: linkerd-crds
      version: 2026.8.3
---
apiVersion: helm.toolkit.fluxcd.io/v2
kind: HelmRelease
metadata:
  name: linkerd
spec:
  chart:
    spec:
      chart: linkerd-control-plane
      version: 2026.8.4
`
	linkerdChangelog = `# Changelog

## [2.16.0](https://example.test/compare) (2026-10-26)

### Features

* update linkerd core charts to 2026.8.4

## [2.15.2](https://example.test/compare) (2026-10-01)

### Bug Fixes

* restart the proxies after an upgrade

## [2.15.1](https://example.test/compare) (2026-09-20)

### Bug Fixes

* an older fix
`
	runtimeConfigChangelog = `# Changelog

## 0.8.0 (2026-12-01)

### Features

* give the keys volume another storage class

## 0.7.1 (2026-10-22)
`
)

func gitopsManifests(t *testing.T) source {
	t.Helper()
	return gitopsManifestsWith(t, nil)
}

// gitopsManifestsWith serves the repository with the files in replaced in place of its own.
func gitopsManifestsWith(t *testing.T, replaced map[string]string) source {
	t.Helper()
	files := map[string]string{
		"/main/oci/releaseconfig.json":                                                           releaseConfig,
		"/oci-linkerd-v2.16.0/oci/linkerd/base/helmrelease.yaml":                                 linkerdRelease,
		"/oci-linkerd-v2.16.0/oci/linkerd/CHANGELOG.md":                                          linkerdChangelog,
		"/oci-container-runtime-aks-config-v0.8.0/oci/container-runtime-aks-config/CHANGELOG.md": runtimeConfigChangelog,
	}
	maps.Copy(files, replaced)
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		content, ok := files[r.URL.Path]
		if !ok {
			http.NotFound(w, r)
			return
		}
		if _, err := w.Write([]byte(content)); err != nil {
			t.Errorf("write %s: %v", r.URL.Path, err)
		}
	}))
	t.Cleanup(server.Close)
	return source{url: server.URL, client: server.Client()}
}

func cluster(ring string) runtimecluster.Cluster {
	c := runtimecluster.Current()
	c.Ring = ring
	c.Packages.Linkerd = runtimecluster.Package{Version: "2.15.1", Chart: "2026.7.2"}
	c.Packages.Traefik = runtimecluster.Package{Version: "3.10.1", Chart: "39.0.8"}
	c.Packages.ContainerRuntimeAKSConfig = runtimecluster.Package{Version: "0.7.1", Chart: ""}
	return c
}

func TestUpdateTakesTheRingsVersions(t *testing.T) {
	updated, changes, err := update(context.Background(), gitopsManifests(t), cluster("at_ring1"))
	if err != nil {
		t.Fatalf("update() error = %v", err)
	}

	want := cluster("at_ring1").Packages
	want.Linkerd = runtimecluster.Package{Version: "2.16.0", Chart: "2026.8.4"}
	want.ContainerRuntimeAKSConfig = runtimecluster.Package{Version: "0.8.0", Chart: ""}
	if updated.Packages != want {
		t.Fatalf("update() packages = %+v, want %+v", updated.Packages, want)
	}
	if len(changes) != 2 || changes[0].name != "linkerd" || changes[1].name != "container-runtime-aks-config" {
		t.Fatalf("update() changes = %+v, want linkerd and container-runtime-aks-config", changes)
	}
}

func TestUpdateGivesTheChangelogAfterTheVersionWeHad(t *testing.T) {
	_, changes, err := update(context.Background(), gitopsManifests(t), cluster("at_ring1"))
	if err != nil {
		t.Fatalf("update() error = %v", err)
	}

	changelog := changes[0].changelog
	for _, want := range []string{"## [2.16.0]", "update linkerd core charts", "## [2.15.2]", "restart the proxies"} {
		if !strings.Contains(changelog, want) {
			t.Errorf("changelog lacks %q:\n%s", want, changelog)
		}
	}
	for _, unwanted := range []string{"# Changelog", "2.15.1", "an older fix"} {
		if strings.Contains(changelog, unwanted) {
			t.Errorf("changelog has %q:\n%s", unwanted, changelog)
		}
	}
	if got := changes[1].changelog; !strings.Contains(got, "another storage class") || strings.Contains(got, "0.7.1") {
		t.Errorf("changelog of container-runtime-aks-config = %q, want 0.8.0 only", got)
	}
}

func TestUpdateChangesNothingWhenTheRingHasOurVersions(t *testing.T) {
	updated, changes, err := update(context.Background(), gitopsManifests(t), cluster("prod_ring2"))
	if err != nil {
		t.Fatalf("update() error = %v", err)
	}
	if len(changes) != 0 || updated != cluster("prod_ring2") {
		t.Fatalf("update() = %+v with changes %+v, want no change", updated, changes)
	}
}

func TestUpdateFailsForARingWithoutThePackage(t *testing.T) {
	_, _, err := update(context.Background(), gitopsManifests(t), cluster("tt_ring1"))
	if !errors.Is(err, errNotInRing) {
		t.Fatalf("update() error = %v, want errNotInRing", err)
	}
}

func TestUpdateFailsWhenThePackageHasNoReleaseOfTheChart(t *testing.T) {
	manifests := gitopsManifestsWith(t, map[string]string{
		"/oci-linkerd-v2.16.0/oci/linkerd/base/helmrelease.yaml": strings.ReplaceAll(
			linkerdRelease, "chart: linkerd-control-plane", "chart: linkerd-viz",
		),
	})
	_, _, err := update(context.Background(), manifests, cluster("at_ring1"))
	if !errors.Is(err, errNoChart) {
		t.Fatalf("update() error = %v, want errNoChart", err)
	}
}

func TestUpdateSaysWhenTheChangelogDoesNotReachTheVersionWeHad(t *testing.T) {
	ahead := cluster("at_ring1")
	ahead.Packages.Linkerd.Version = "2.17.0"
	_, changes, err := update(context.Background(), gitopsManifests(t), ahead)
	if err != nil {
		t.Fatalf("update() error = %v", err)
	}
	if got := changes[0].changelog; !strings.Contains(got, "has no 2.17.0") || strings.Contains(got, "an older fix") {
		t.Fatalf("changelog = %q, want that it has no 2.17.0, without the history", got)
	}
}

func TestSummaryNamesTheChartOnlyWhenItChanges(t *testing.T) {
	text := summary("at_ring1", []change{
		{
			name:      "linkerd",
			from:      runtimecluster.Package{Version: "2.15.1", Chart: "2026.7.2"},
			to:        runtimecluster.Package{Version: "2.16.0", Chart: "2026.8.4"},
			changelog: "## [2.16.0]\n\n### Features",
		},
		{
			name:      "traefik",
			from:      runtimecluster.Package{Version: "3.10.0", Chart: "39.0.8"},
			to:        runtimecluster.Package{Version: "3.10.1", Chart: "39.0.8"},
			changelog: "## [3.10.1]",
		},
	})
	for _, want := range []string{
		"### linkerd 2.15.1 to 2.16.0, chart 2026.7.2 to 2026.8.4\n",
		"#### [2.16.0]\n\n##### Features",
		"### traefik 3.10.0 to 3.10.1\n",
	} {
		if !strings.Contains(text, want) {
			t.Errorf("summary lacks %q:\n%s", want, text)
		}
	}
}
