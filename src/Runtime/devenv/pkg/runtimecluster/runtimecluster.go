// Package runtimecluster holds the versions of a runtime cluster that the kind fixture emulates.
package runtimecluster

import (
	"bytes"
	_ "embed"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
	"time"
)

// File is the path of runtime-cluster.json from the root of the repository.
const File = "src/Runtime/devenv/pkg/runtimecluster/runtime-cluster.json"

//go:embed runtime-cluster.json
var file []byte

var (
	errIncomplete = errors.New("runtime-cluster.json leaves a version empty")
	errNotADay    = errors.New("runtime-cluster.json has a verified that is not a day, as 2006-01-02")
)

// A broken file fails every user of the package when it starts, as the file is part of the build.
var current = mustDecode(file)

// Cluster is what the kind fixture emulates of a runtime cluster.
type Cluster struct {
	Kubernetes Kubernetes `json:"kubernetes"`
	Flux       Flux       `json:"flux"`
	// Ring is the platform team's release ring that Packages follow. A package reaches the runtime clusters of the
	// other rings after this one.
	Ring     string   `json:"ring"`
	Packages Packages `json:"packages"`
}

// Kubernetes is the cluster's Kubernetes version.
type Kubernetes struct {
	// Version is the minor version, such as 1.35. The runtime clusters take patches on their own.
	Version string `json:"version"`
	// NodeImage is the kind node image of that minor version.
	NodeImage string `json:"nodeImage"`
	// Verified is the day someone read Version from the runtime clusters of Ring.
	Verified string `json:"verified"`
}

// Flux is the Flux distribution the cluster runs.
type Flux struct {
	// Version is the release whose controllers the runtime clusters run. Azure updates them, as the AKS Flux
	// extension, without a release of its own to follow.
	Version string `json:"version"`
	// Verified is the day someone read the controllers' versions from the runtime clusters of Ring.
	Verified string `json:"verified"`
}

// Packages are the platform team's packages (dis-way/gitops-manifests) that the fixture emulates.
type Packages struct {
	Linkerd Package `json:"linkerd"`
	Traefik Package `json:"traefik"`
	// ContainerRuntimeAKSConfig gives apps their keys volume and secrets. The fixture has its own objects in their
	// place (manifests.BuildAppPlatform), so they are compared by hand when the version changes.
	ContainerRuntimeAKSConfig Package `json:"container-runtime-aks-config"`
}

// Package is one of the platform team's packages.
type Package struct {
	// Version is the package's version in the ring.
	Version string `json:"version"`
	// Chart is the version of the Helm chart the package installs, for a package the fixture installs the chart of.
	Chart string `json:"chart,omitempty"`
}

// Current returns the runtime cluster that the kind fixture emulates.
func Current() Cluster {
	return current
}

// Encode writes cluster as runtime-cluster.json holds it.
func Encode(cluster Cluster) ([]byte, error) {
	var buffer bytes.Buffer
	encoder := json.NewEncoder(&buffer)
	encoder.SetEscapeHTML(false)
	encoder.SetIndent("", "  ")
	if err := encoder.Encode(cluster); err != nil {
		return nil, fmt.Errorf("write runtime-cluster.json: %w", err)
	}
	return buffer.Bytes(), nil
}

func mustDecode(data []byte) Cluster {
	cluster, err := decode(data)
	if err != nil {
		panic(err)
	}
	return cluster
}

func decode(data []byte) (Cluster, error) {
	var cluster Cluster
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(&cluster); err != nil {
		return Cluster{}, fmt.Errorf("read runtime-cluster.json: %w", err)
	}
	versions := []string{
		cluster.Kubernetes.Version,
		cluster.Kubernetes.NodeImage,
		cluster.Flux.Version,
		cluster.Ring,
		cluster.Packages.Linkerd.Version,
		cluster.Packages.Linkerd.Chart,
		cluster.Packages.Traefik.Version,
		cluster.Packages.Traefik.Chart,
		cluster.Packages.ContainerRuntimeAKSConfig.Version,
	}
	if slices.Contains(versions, "") {
		return Cluster{}, errIncomplete
	}
	for _, verified := range []string{cluster.Kubernetes.Verified, cluster.Flux.Verified} {
		if _, err := time.Parse(time.DateOnly, verified); err != nil {
			return Cluster{}, fmt.Errorf("%w: %q", errNotADay, verified)
		}
	}
	return cluster, nil
}
