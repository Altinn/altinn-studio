// Command tester starts the devenv cluster the app chart's e2e tests run in, and runs them.
//
//	go run ./cmd/tester start   starts the cluster, with what a runtime cluster gives apps
//	go run ./cmd/tester stop    stops it
//	go run ./cmd/tester test    runs the e2e tests, starting the cluster outside CI
package main

import (
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"syscall"
	"time"

	"altinn.studio/devenv/pkg/projectroot"
	"altinn.studio/devenv/pkg/resource"
	"altinn.studio/devenv/pkg/runtimes/kind"
)

const (
	// The chart's folder in the repository, which holds devenv's cache for the cluster.
	chartPath        = "charts/app"
	cachePath        = "charts/app/.cache"
	exitCodeCanceled = 130
	// StandInImage is the image the e2e tests give apps, which kind's nodes pull from devenv's registry.
	standInImage = "localhost:5001/app-chart-stand-in:latest"
	// The .NET stand-ins for an app on runtime version 9, one per kind of image such an app has.
	alpineImage   = "localhost:5001/app-chart-stand-in-alpine:latest"
	chiseledImage = "localhost:5001/app-chart-stand-in-chiseled:latest"
)

func main() {
	if len(os.Args) < 2 {
		fmt.Fprintln(os.Stderr, "Usage: tester start|stop|test")
		os.Exit(1)
	}
	var err error
	switch os.Args[1] {
	case "start":
		err = start()
	case "stop":
		err = stop()
	case "test":
		err = test()
	default:
		err = fmt.Errorf("unknown command %q", os.Args[1])
	}
	if err != nil {
		if exitErr, ok := errors.AsType[*exec.ExitError](err); ok {
			os.Exit(exitErr.ExitCode())
		}
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func start() error {
	runtime, err := setupRuntime()
	if err != nil {
		return err
	}
	return closeRuntime(runtime)
}

func stop() error {
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		return fmt.Errorf("find the repository root: %w", err)
	}
	runtime, err := kind.LoadCurrent(filepath.Join(root, cachePath))
	if err != nil {
		return fmt.Errorf("load the cluster: %w", err)
	}
	if err := runtime.Stop(); err != nil {
		return fmt.Errorf("stop the cluster: %w", err)
	}
	return closeRuntime(runtime)
}

func test() error {
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		return fmt.Errorf("find the repository root: %w", err)
	}
	var runtime *kind.KindContainerRuntime
	if os.Getenv("CI") != "" {
		runtime, err = kind.LoadCurrent(filepath.Join(root, cachePath))
	} else {
		runtime, err = setupRuntime()
	}
	if err != nil {
		return err
	}
	defer func() { _ = runtime.Close() }()

	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer cancel()
	// Arguments after test go to go test, such as -run.
	args := append([]string{"test", "-tags", "e2e", "-count=1", "-timeout", "40m", "-v", "./e2e/"}, os.Args[2:]...)
	cmd := exec.CommandContext(ctx, "go", args...)
	cmd.Dir = filepath.Join(root, chartPath, "test")
	cmd.Stdout, cmd.Stderr = os.Stdout, os.Stderr
	cmd.Env = append(os.Environ(),
		"APP_CHART_E2E_CONTEXT="+runtime.GetContextName(),
		"APP_CHART_E2E_IMAGE="+standInImage,
		"APP_CHART_E2E_ALPINE_IMAGE="+alpineImage,
		"APP_CHART_E2E_CHISELED_IMAGE="+chiseledImage,
	)
	if err := cmd.Run(); err != nil {
		if ctx.Err() != nil {
			os.Exit(exitCodeCanceled)
		}
		return err
	}
	return nil
}

func setupRuntime() (*kind.KindContainerRuntime, error) {
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		return nil, fmt.Errorf("find the repository root: %w", err)
	}
	options := kind.DefaultOptions()
	// The chart renders Linkerd's Server and ServerAuthorization, and apps run in the mesh.
	options.IncludeLinkerd = true
	runtime, err := kind.New(kind.KindContainerRuntimeVariantMinimal, filepath.Join(root, cachePath), options)
	if err != nil {
		return nil, fmt.Errorf("create the cluster: %w", err)
	}
	graph, err := runtime.Graph()
	if err != nil {
		_ = runtime.Close()
		return nil, fmt.Errorf("build the cluster's graph: %w", err)
	}
	image := &resource.BuiltImage{
		ContextPath: filepath.Join(root, chartPath, "test/app"),
		Dockerfile:  filepath.Join(root, chartPath, "test/app/Dockerfile"),
		Tag:         "app-chart-stand-in:latest",
	}
	published := &resource.PublishedImage{
		Ref:       standInImage,
		Source:    resource.Ref(image),
		DependsOn: []resource.ResourceRef{runtime.RegistryRef()},
	}
	dotnetApp := filepath.Join(root, chartPath, "test/dotnet-app")
	alpine := &resource.BuiltImage{
		ContextPath: dotnetApp,
		Dockerfile:  filepath.Join(dotnetApp, "alpine.Dockerfile"),
		Tag:         "app-chart-stand-in-alpine:latest",
	}
	chiseled := &resource.BuiltImage{
		ContextPath: dotnetApp,
		Dockerfile:  filepath.Join(dotnetApp, "chiseled.Dockerfile"),
		Tag:         "app-chart-stand-in-chiseled:latest",
	}
	resources := []resource.Resource{image, published, alpine, chiseled}
	for ref, source := range map[string]*resource.BuiltImage{alpineImage: alpine, chiseledImage: chiseled} {
		resources = append(resources, &resource.PublishedImage{
			Ref:       ref,
			Source:    resource.Ref(source),
			DependsOn: []resource.ResourceRef{runtime.RegistryRef()},
		})
	}
	cluster := &resource.KubernetesObjectSet{
		Name:      "app-chart-cluster",
		Cluster:   runtime.ClusterRef(),
		Path:      filepath.Join(root, chartPath, "test/e2e/cluster"),
		DependsOn: []resource.ResourceRef{runtime.BaseInfrastructureRef()},
	}
	if err := graph.AddAll(append(resources, cluster)...); err != nil {
		_ = runtime.Close()
		return nil, fmt.Errorf("add the e2e resources: %w", err)
	}
	executor, err := runtime.Executor()
	if err != nil {
		_ = runtime.Close()
		return nil, fmt.Errorf("create the executor: %w", err)
	}
	start := time.Now()
	if _, err := executor.Apply(context.Background(), graph); err != nil {
		_ = runtime.Close()
		return nil, fmt.Errorf("start the cluster: %w", err)
	}
	fmt.Printf("Cluster ready in %s\n", time.Since(start).Round(time.Second))
	return runtime, nil
}

func closeRuntime(runtime *kind.KindContainerRuntime) error {
	if err := runtime.Close(); err != nil {
		return fmt.Errorf("close the cluster: %w", err)
	}
	return nil
}
