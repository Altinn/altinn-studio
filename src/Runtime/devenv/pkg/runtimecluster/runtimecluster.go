// Package runtimecluster holds the versions of a runtime cluster that the kind fixture emulates.
package runtimecluster

import (
	"bytes"
	_ "embed"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
)

//go:embed runtime-cluster.json
var file []byte

var errIncomplete = errors.New("runtime-cluster.json leaves a version empty")

// A broken file fails every user of the package when it starts, as the file is part of the build.
var current = mustDecode(file)

// Cluster is what the kind fixture emulates of a runtime cluster.
type Cluster struct {
	Kubernetes Kubernetes `json:"kubernetes"`
	Flux       Flux       `json:"flux"`
	Packages   Packages   `json:"packages"`
}

// Kubernetes is the cluster's Kubernetes version.
type Kubernetes struct {
	// Version is the minor version, such as 1.35. The runtime clusters take patches on their own.
	Version string `json:"version"`
	// NodeImage is the kind node image of that minor version.
	NodeImage string `json:"nodeImage"`
}

// Flux is the Flux distribution the cluster runs.
type Flux struct {
	Version string `json:"version"`
}

// Packages are the platform team's packages (dis-way/gitops-manifests) that the fixture emulates.
type Packages struct {
	Linkerd Package `json:"linkerd"`
	Traefik Package `json:"traefik"`
}

// Package is one of the platform team's packages.
type Package struct {
	// Chart is the version of the Helm chart the package installs.
	Chart string `json:"chart"`
}

// Current returns the runtime cluster that the kind fixture emulates.
func Current() Cluster {
	return current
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
		cluster.Packages.Linkerd.Chart,
		cluster.Packages.Traefik.Chart,
	}
	if slices.Contains(versions, "") {
		return Cluster{}, errIncomplete
	}
	return cluster, nil
}
