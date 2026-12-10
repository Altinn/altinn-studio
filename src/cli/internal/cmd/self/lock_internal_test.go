package self

import (
	"context"
	"errors"
	"flag"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"

	containerruntime "altinn.studio/devenv/pkg/container"
	containermock "altinn.studio/devenv/pkg/container/mock"
	containertypes "altinn.studio/devenv/pkg/container/types"
	containerbackend "altinn.studio/devenv/pkg/resource/executor/container"
	"altinn.studio/studioctl/internal/cmd/env/localtest/components"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/envlease"
	"altinn.studio/studioctl/internal/ui"
)

var errLockTestRuntimeUnreachable = errors.New("container runtime unreachable")

// TestSelfLeaseHelperProcess is not a test: the tests below run it as another process that sleeps.
func TestSelfLeaseHelperProcess(t *testing.T) {
	t.Parallel()

	if args := flag.Args(); len(args) == 1 && args[0] == "sleep" {
		time.Sleep(time.Minute)
		os.Exit(0)
	}
}

func TestSelfCommandsRefuseToStopAnEnvironmentOthersUse(t *testing.T) {
	t.Parallel()

	for _, tc := range []struct {
		client      *containermock.Client
		clientErr   error
		name        string
		force       bool
		deletesData bool
		wantInUse   bool
	}{
		{name: "running", client: runningLocaltestClient(), wantInUse: true},
		{name: "running with force", client: runningLocaltestClient(), force: true},
		{name: "stopped", client: containermock.New()},
		{name: "stopped, deleting its data", client: containermock.New(), deletesData: true, wantInUse: true},
		{name: "runtime unreachable", clientErr: errLockTestRuntimeUnreachable, wantInUse: true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			cfg := selfTransitionTestConfig(t)
			cfg.EnvDir = filepath.Join(t.TempDir(), "env")
			cfg.Images = config.DefaultImages()
			if _, err := envlease.NewStore(cfg).Take(otherRunningProcess(t), "/work/other"); err != nil {
				t.Fatalf("Take() error = %v", err)
			}
			transition := &Transition{
				cfg: cfg,
				out: ui.NewOutput(io.Discard, io.Discard, false),
				containerClient: func(context.Context) (containerruntime.ContainerClient, error) {
					if tc.clientErr != nil {
						return nil, tc.clientErr
					}
					return tc.client, nil
				},
			}

			lock, err := transition.LockUnlessEnvInUse(context.Background(), "self update", tc.force, tc.deletesData)
			if lock != nil {
				if closeErr := lock.Close(); closeErr != nil {
					t.Fatalf("Close() error = %v", closeErr)
				}
			}
			if tc.wantInUse {
				if !errors.Is(err, envlease.ErrInUse) || !strings.Contains(err.Error(), "self update --force") {
					t.Fatalf("LockUnlessEnvInUse() error = %v, want %v naming self update --force",
						err, envlease.ErrInUse)
				}
				return
			}
			if err != nil {
				t.Fatalf("LockUnlessEnvInUse() error = %v", err)
			}
		})
	}
}

// runningLocaltestClient returns a container client on which only the localtest container exists, and runs.
func runningLocaltestClient() *containermock.Client {
	client := containermock.New()
	client.ContainerInspectFunc = func(_ context.Context, nameOrID string) (containertypes.ContainerInfo, error) {
		if nameOrID != components.ContainerLocaltest {
			return containertypes.ContainerInfo{}, containertypes.ErrContainerNotFound
		}
		return containertypes.ContainerInfo{
			Labels: map[string]string{containerbackend.GraphIDLabel: "studioctl-localtest"},
			State:  containertypes.ContainerState{Status: "running", Running: true},
		}, nil
	}
	return client
}

// otherRunningProcess starts a process that runs until the test ends, and returns its pid.
func otherRunningProcess(t *testing.T) int {
	t.Helper()

	ctx, cancel := context.WithCancel(context.Background())
	cmd := exec.CommandContext(ctx, os.Args[0], "-test.run=^TestSelfLeaseHelperProcess$", "--", "sleep")
	if err := cmd.Start(); err != nil {
		cancel()
		t.Fatalf("start helper process: %v", err)
	}
	t.Cleanup(func() {
		cancel()
		if err := cmd.Wait(); err == nil {
			t.Log("helper process ended before it was stopped")
		}
	})
	return cmd.Process.Pid
}
