//nolint:testpackage // Same-package test uses the mock client wiring like the reset tests.
package localtest

import (
	"context"
	"errors"
	"io"
	"testing"

	containermock "altinn.studio/devenv/pkg/container/mock"
	containertypes "altinn.studio/devenv/pkg/container/types"
	envtypes "altinn.studio/studioctl/internal/cmd/env"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/ui"
)

// Stopping only inspects and removes containers, so it must not wait for the runtime's version and security
// options, which Details asks the runtime for.
func TestDown_DoesNotAskForRuntimeDetails(t *testing.T) {
	client := containermock.New()
	client.DetailsFunc = func(context.Context) containertypes.RuntimeDetails {
		t.Error("Details() called")
		return containertypes.RuntimeDetails{}
	}
	env := NewEnv(
		&config.Config{DataDir: t.TempDir(), Images: testResetImages()},
		ui.NewOutput(io.Discard, io.Discard, false),
		client,
	)
	if err := env.Down(t.Context()); !errors.Is(err, envtypes.ErrAlreadyStopped) {
		t.Fatalf("Down() error = %v, want %v", err, envtypes.ErrAlreadyStopped)
	}
}
