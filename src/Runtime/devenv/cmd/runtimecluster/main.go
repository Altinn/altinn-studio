// Package main updates runtime-cluster.json with the versions of the platform team's packages in its ring.
package main

import (
	"context"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"time"

	"altinn.studio/devenv/pkg/projectroot"
	"altinn.studio/devenv/pkg/runtimecluster"
)

const (
	timeout  = time.Minute
	fileMode = 0o644
)

func main() {
	if err := run(os.Stdout); err != nil {
		fmt.Fprintf(os.Stderr, "Error: %v\n", err)
		os.Exit(1)
	}
}

func run(out io.Writer) error {
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()

	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		return fmt.Errorf("find the repository root: %w", err)
	}

	cluster := runtimecluster.Current()
	manifests := source{url: gitopsManifestsURL, client: http.DefaultClient}
	updated, changes, err := update(ctx, manifests, cluster)
	if err != nil {
		return err
	}
	if len(changes) == 0 {
		_, err = fmt.Fprintf(out, "%s has the versions of %s.\n", filepath.Base(runtimecluster.File), cluster.Ring)
		return err //nolint:wrapcheck // Writing to stdout fails with an error that says so.
	}

	data, err := runtimecluster.Encode(updated)
	if err != nil {
		return fmt.Errorf("write %s: %w", runtimecluster.File, err)
	}
	path := filepath.Join(root, filepath.FromSlash(runtimecluster.File))
	if err = os.WriteFile(path, data, fileMode); err != nil {
		return fmt.Errorf("write %s: %w", runtimecluster.File, err)
	}
	_, err = io.WriteString(out, summary(cluster.Ring, changes))
	return err //nolint:wrapcheck // Writing to stdout fails with an error that says so.
}
