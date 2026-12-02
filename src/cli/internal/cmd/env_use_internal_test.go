package cmd

import (
	"context"
	"errors"
	"flag"
	"io"
	"os"
	"os/exec"
	"strings"
	"testing"
	"time"

	"altinn.studio/devenv/pkg/container/mock"
	containertypes "altinn.studio/devenv/pkg/container/types"
	containerbackend "altinn.studio/devenv/pkg/resource/executor/container"
	"altinn.studio/studioctl/internal/cmd/env/localtest/components"
	"altinn.studio/studioctl/internal/envlease"
	"altinn.studio/studioctl/internal/ui"
)

const envLeaseHelperRun = "-test.run=^TestEnvLeaseHelperProcess$"

// TestEnvLeaseHelperProcess is not a test: the tests below run it as another process that sleeps.
func TestEnvLeaseHelperProcess(t *testing.T) {
	t.Parallel()

	if args := flag.Args(); len(args) == 1 && args[0] == "sleep" {
		time.Sleep(time.Minute)
		os.Exit(0)
	}
}

func TestEnvDownRefusesWhileAnotherProcessUsesTheEnvironment(t *testing.T) {
	t.Parallel()

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	store := envlease.NewStore(command.cfg)
	if _, err := store.Take(os.Getpid(), "/work/own"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}
	if err := command.refuseIfInUse("down", false); err != nil {
		t.Fatalf("refuseIfInUse() with only its own lease error = %v", err)
	}

	if _, err := store.Take(otherRunningProcess(t), "/work/other"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}
	err := command.refuseIfInUse("down", false)
	if !errors.Is(err, errEnvironmentInUse) {
		t.Fatalf("refuseIfInUse() error = %v, want %v", err, errEnvironmentInUse)
	}
	if !strings.Contains(err.Error(), "/work/other") || !strings.Contains(err.Error(), "env down --force") {
		t.Fatalf("refuseIfInUse() error = %q, want the other process and --force named", err)
	}
	if err := command.refuseIfInUse("down", true); err != nil {
		t.Fatalf("refuseIfInUse() with force error = %v", err)
	}
}

func TestEnvUpRefusesToChangeAnEnvironmentOthersUse(t *testing.T) {
	t.Parallel()

	client := mock.New()
	client.ContainerInspectFunc = func(_ context.Context, nameOrID string) (containertypes.ContainerInfo, error) {
		if nameOrID != components.ContainerLocaltest {
			return containertypes.ContainerInfo{}, containertypes.ErrContainerNotFound
		}
		return containertypes.ContainerInfo{
			Labels: map[string]string{containerbackend.GraphIDLabel: "studioctl-localtest"},
			State:  containertypes.ContainerState{Status: "running", Running: true},
		}, nil
	}

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	if _, err := envlease.NewStore(command.cfg).Take(otherRunningProcess(t), "/work/other"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}

	err := command.runLocaltestUp(context.Background(), client, envUpFlags{
		runtime:           runtimeLocaltest,
		detach:            true,
		devWorkflowEngine: true,
	})
	if !errors.Is(err, errEnvironmentInUse) {
		t.Fatalf("runLocaltestUp() error = %v, want %v", err, errEnvironmentInUse)
	}
	if !strings.Contains(err.Error(), "/work/other") || !strings.Contains(err.Error(), "env up --force") {
		t.Fatalf("upUnlessInUse() error = %q, want the other process and --force named", err)
	}
}

func TestEnvUseMarksTheCallingProcess(t *testing.T) {
	t.Parallel()

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	if err := command.runUse(context.Background(), nil); err != nil {
		t.Fatalf("runUse() error = %v", err)
	}

	leases, err := envlease.NewStore(command.cfg).Active()
	if err != nil {
		t.Fatalf("Active() error = %v", err)
	}
	if len(leases) != 1 || leases[0].PID != os.Getppid() {
		t.Fatalf("Active() = %+v, want a lease for pid %d", leases, os.Getppid())
	}
}

// otherRunningProcess starts a process that runs until the test ends, and returns its pid.
func otherRunningProcess(t *testing.T) int {
	t.Helper()

	ctx, cancel := context.WithCancel(context.Background())
	cmd := exec.CommandContext(ctx, os.Args[0], envLeaseHelperRun, "--", "sleep")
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
