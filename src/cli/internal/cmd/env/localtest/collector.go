package localtest

import (
	"context"
	"errors"
	"fmt"
	"time"

	"altinn.studio/devenv/pkg/container"
	"altinn.studio/devenv/pkg/container/types"
	"altinn.studio/studioctl/internal/cmd/env/localtest/components"
	"altinn.studio/studioctl/internal/envtopology"
)

// collectorCheckTimeout bounds DetectCollectorEndpoint, which an app run waits on.
const collectorCheckTimeout = time.Second

// CollectorEndpoint is the OTLP endpoint of the environment's collector while it runs, and empty otherwise. It reads
// the collector container's state rather than how the environment was started, so it answers for an environment an
// earlier command started. A process on the host and a container on the environment's network reach the collector at
// the same address, since its host name is also the collector's network alias.
func CollectorEndpoint(
	ctx context.Context,
	client container.ContainerClient,
	topology envtopology.Local,
) (string, error) {
	state, err := client.ContainerState(ctx, components.ContainerOtelCollector)
	switch {
	case errors.Is(err, types.ErrContainerNotFound):
		return "", nil
	case err != nil:
		return "", fmt.Errorf("check %s: %w", components.ContainerOtelCollector, err)
	case !state.Running || state.Paused:
		return "", nil
	default:
		return topology.OTelURL(), nil
	}
}

// DetectCollectorEndpoint is CollectorEndpoint on the container runtime it detects, within a second.
func DetectCollectorEndpoint(ctx context.Context, topology envtopology.Local) (string, error) {
	return detectCollectorEndpoint(ctx, container.Detect, topology)
}

func detectCollectorEndpoint(
	ctx context.Context,
	detect func(context.Context) (container.ContainerClient, error),
	topology envtopology.Local,
) (string, error) {
	ctx, cancel := context.WithTimeout(ctx, collectorCheckTimeout)
	defer cancel()

	client, err := detect(ctx)
	if err != nil {
		return "", fmt.Errorf("connect to container runtime: %w", err)
	}
	endpoint, err := CollectorEndpoint(ctx, client, topology)
	if closeErr := client.Close(); closeErr != nil {
		err = errors.Join(err, fmt.Errorf("close container client: %w", closeErr))
	}
	return endpoint, err
}
