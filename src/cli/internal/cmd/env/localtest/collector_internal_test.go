package localtest

import (
	"context"
	"errors"
	"testing"

	"altinn.studio/devenv/pkg/container"
	"altinn.studio/devenv/pkg/container/mock"
	"altinn.studio/devenv/pkg/container/types"
	"altinn.studio/studioctl/internal/cmd/env/localtest/components"
	"altinn.studio/studioctl/internal/envtopology"
)

var errRuntime = errors.New("connection refused")

func TestCollectorEndpoint(t *testing.T) {
	t.Parallel()

	tests := []struct {
		err       error
		detectErr error
		name      string
		want      string
		state     types.ContainerState
		wantErr   bool
	}{
		{
			name:  "running",
			state: types.ContainerState{Status: "running", Running: true},
			want:  "http://otel.local.altinn.cloud:4317",
		},
		{name: "exited", state: types.ContainerState{Status: "exited"}},
		{name: "paused", state: types.ContainerState{Status: "paused", Running: true, Paused: true}},
		{name: "not created", err: types.ErrContainerNotFound},
		{name: "runtime error", err: errRuntime, wantErr: true},
		{name: "no runtime", detectErr: errRuntime, wantErr: true},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			client := mock.New()
			client.ContainerStateFunc = func(_ context.Context, name string) (types.ContainerState, error) {
				if name != components.ContainerOtelCollector {
					t.Errorf("ContainerState(%q), want %q", name, components.ContainerOtelCollector)
				}
				return tt.state, tt.err
			}
			detect := func(context.Context) (container.ContainerClient, error) {
				if tt.detectErr != nil {
					return nil, tt.detectErr
				}
				return client, nil
			}

			got, err := detectCollectorEndpoint(t.Context(), detect, envtopology.NewLocal("8000"))
			if (err != nil) != tt.wantErr {
				t.Fatalf("detectCollectorEndpoint() error = %v, wantErr %v", err, tt.wantErr)
			}
			if got != tt.want {
				t.Errorf("detectCollectorEndpoint() = %q, want %q", got, tt.want)
			}
		})
	}
}
