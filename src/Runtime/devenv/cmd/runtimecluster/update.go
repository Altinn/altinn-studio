package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"regexp"
	"strings"

	"sigs.k8s.io/yaml"

	"altinn.studio/devenv/pkg/runtimecluster"
)

const (
	// gitopsManifestsURL serves the files of dis-way/gitops-manifests at a branch or tag.
	gitopsManifestsURL = "https://raw.githubusercontent.com/dis-way/gitops-manifests"
	maxFileSize        = 4 << 20
)

var (
	errNotInRing    = errors.New("the ring has no version of the package")
	errNoChart      = errors.New("the package has no HelmRelease of the chart")
	errUnexpected   = errors.New("unexpected response")
	changelogHeader = regexp.MustCompile(`^## \[?(\d+\.\d+\.\d+)\]?`)
)

// source reads the platform team's packages.
type source struct {
	client *http.Client
	url    string
}

// change is a package whose version in the ring differs from runtime-cluster.json's.
type change struct {
	name      string
	changelog string
	from      runtimecluster.Package
	to        runtimecluster.Package
}

// update gives cluster the versions that its ring has of the packages, and what changed.
func update(ctx context.Context, manifests source, cluster runtimecluster.Cluster) (
	runtimecluster.Cluster, []change, error,
) {
	versions, err := manifests.ringVersions(ctx, cluster.Ring)
	if err != nil {
		return cluster, nil, err
	}

	packages := []struct {
		pkg *runtimecluster.Package
		// chart is the Helm chart of the package that the fixture installs, when it installs one.
		chart string
		name  string
	}{
		{name: "linkerd", pkg: &cluster.Packages.Linkerd, chart: "linkerd-control-plane"},
		{name: "traefik", pkg: &cluster.Packages.Traefik, chart: "traefik"},
		{name: "container-runtime-aks-config", pkg: &cluster.Packages.ContainerRuntimeAKSConfig, chart: ""},
	}
	var changes []change
	for _, p := range packages {
		version, ok := versions[p.name]
		if !ok {
			return cluster, nil, fmt.Errorf("%w: %s in %s", errNotInRing, p.name, cluster.Ring)
		}
		if version == p.pkg.Version {
			continue
		}
		next := runtimecluster.Package{Version: version, Chart: ""}
		if p.chart != "" {
			if next.Chart, err = manifests.chartVersion(ctx, p.name, version, p.chart); err != nil {
				return cluster, nil, err
			}
		}
		changelog, changelogErr := manifests.changelog(ctx, p.name, p.pkg.Version, version)
		if changelogErr != nil {
			return cluster, nil, changelogErr
		}
		changes = append(changes, change{name: p.name, from: *p.pkg, to: next, changelog: changelog})
		*p.pkg = next
	}
	return cluster, changes, nil
}

// ringVersions gives each package's version in the ring.
func (s source) ringVersions(ctx context.Context, ring string) (map[string]string, error) {
	data, err := s.get(ctx, "main", "oci/releaseconfig.json")
	if err != nil {
		return nil, err
	}
	var config map[string]map[string]string
	if err = json.Unmarshal(data, &config); err != nil {
		return nil, fmt.Errorf("read releaseconfig.json: %w", err)
	}
	versions := make(map[string]string, len(config))
	for name, rings := range config {
		if version, ok := rings[ring]; ok {
			versions[name] = version
		}
	}
	return versions, nil
}

// chartVersion gives the version of chart that the package installs at version.
func (s source) chartVersion(ctx context.Context, name, version, chart string) (string, error) {
	data, err := s.get(ctx, tag(name, version), "oci/"+name+"/base/helmrelease.yaml")
	if err != nil {
		return "", err
	}
	for document := range strings.SplitSeq(string(data), "\n---") {
		var release struct {
			Kind string `json:"kind"`
			Spec struct {
				Chart struct {
					Spec struct {
						Chart   string `json:"chart"`
						Version string `json:"version"`
					} `json:"spec"`
				} `json:"chart"`
			} `json:"spec"`
		}
		if yaml.Unmarshal([]byte(document), &release) != nil || release.Kind != "HelmRelease" {
			continue
		}
		if spec := release.Spec.Chart.Spec; spec.Chart == chart && spec.Version != "" {
			return spec.Version, nil
		}
	}
	return "", fmt.Errorf("%w: %s in %s %s", errNoChart, chart, name, version)
}

// changelog gives the package's changelog after version from, up to version to. When the changelog at to has no
// from, as when the ring went back to an older version, it says so instead of giving the whole history.
func (s source) changelog(ctx context.Context, name, from, to string) (string, error) {
	data, err := s.get(ctx, tag(name, to), "oci/"+name+"/CHANGELOG.md")
	if err != nil {
		return "", err
	}
	var sections []string
	for line := range strings.SplitSeq(string(data), "\n") {
		if header := changelogHeader.FindStringSubmatch(line); header != nil {
			if header[1] == from {
				return strings.TrimSpace(strings.Join(sections, "")), nil
			}
			sections = append(sections, "")
		}
		if len(sections) > 0 {
			sections[len(sections)-1] += line + "\n"
		}
	}
	return fmt.Sprintf("The changelog of %s %s has no %s. Compare the two versions by hand.", name, to, from), nil
}

func (s source) get(ctx context.Context, ref, path string) ([]byte, error) {
	url := s.url + "/" + ref + "/" + path
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, url, http.NoBody)
	if err != nil {
		return nil, fmt.Errorf("get %s: %w", url, err)
	}
	response, err := s.client.Do(request)
	if err != nil {
		return nil, fmt.Errorf("get %s: %w", url, err)
	}
	defer func() { _ = response.Body.Close() }() //nolint:errcheck // The body is read in full, or the read's error is returned.
	if response.StatusCode != http.StatusOK {
		return nil, fmt.Errorf("%w: get %s: %s", errUnexpected, url, response.Status)
	}
	data, err := io.ReadAll(io.LimitReader(response.Body, maxFileSize))
	if err != nil {
		return nil, fmt.Errorf("get %s: %w", url, err)
	}
	return data, nil
}

// tag is the Git tag of the package's release.
func tag(name, version string) string {
	return "oci-" + name + "-v" + version
}

// summary describes the changes in Markdown, for the pull request that makes them.
func summary(ring string, changes []change) string {
	var text strings.Builder
	text.WriteString("Packages that changed in " + ring + ":\n")
	for _, c := range changes {
		text.WriteString("\n### " + c.name + " " + c.from.Version + " to " + c.to.Version)
		if c.to.Chart != c.from.Chart {
			text.WriteString(", chart " + c.from.Chart + " to " + c.to.Chart)
		}
		text.WriteString("\n\n" + demote(c.changelog) + "\n")
	}
	return text.String()
}

// demote puts the changelog's headings below the package's heading.
func demote(changelog string) string {
	lines := strings.Split(changelog, "\n")
	for i, line := range lines {
		if strings.HasPrefix(line, "#") {
			lines[i] = "##" + line
		}
	}
	return strings.Join(lines, "\n")
}
