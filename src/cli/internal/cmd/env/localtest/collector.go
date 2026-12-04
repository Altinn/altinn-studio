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

// collectorCheckTimeout bounds the check for a running collector. `app env` runs whenever an IDE starts an app,
// and the app waits for it.
const collectorCheckTimeout = time.Second

// CollectorEndpoint is the OTLP endpoint of the environment's collector while it runs, and empty otherwise. It reads
// the collector container's state rather than how the environment was started, so it answers for an environment an
// earlier command started. A process on the host and a container on the environment's network reach the collector at
// the same address, since its host name is also the collector's network alias.
func CollectorEndpoint(ctx context.Context, topology envtopology.Local) (string, error) {
	return collectorEndpoint(ctx, container.Detect, topology)
}

func collectorEndpoint(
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
	state, err := client.ContainerState(ctx, components.ContainerOtelCollector)
	closeErr := client.Close()
	if closeErr != nil {
		closeErr = fmt.Errorf("close container client: %w", closeErr)
	}
	switch {
	case errors.Is(err, types.ErrContainerNotFound):
		return "", closeErr
	case err != nil:
		return "", errors.Join(fmt.Errorf("check %s: %w", components.ContainerOtelCollector, err), closeErr)
	case !state.Running:
		return "", closeErr
	default:
		return topology.OTelURL(), closeErr
	}
}
