package cmd

import (
	"bytes"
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

	"altinn.studio/devenv/pkg/container/mock"
	containertypes "altinn.studio/devenv/pkg/container/types"
	containerbackend "altinn.studio/devenv/pkg/resource/executor/container"
	envtypes "altinn.studio/studioctl/internal/cmd/env"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/cmd/env/localtest/components"
	"altinn.studio/studioctl/internal/envlease"
	"altinn.studio/studioctl/internal/ui"
)

const (
	envLeaseHelperRun      = "-test.run=^TestEnvLeaseHelperProcess$"
	envLeaseHelperExitCode = 3
)

// TestEnvLeaseHelperProcess is not a test: the tests below run it as another process, with what it does after --.
func TestEnvLeaseHelperProcess(t *testing.T) {
	t.Parallel()

	args := flag.Args()
	switch {
	case len(args) == 1 && args[0] == "sleep":
		time.Sleep(time.Minute)
		os.Exit(0)
	case len(args) == 2 && args[0] == "use":
		id := os.Getenv(envlease.EnvVar)
		if _, err := os.Stat(filepath.Join(args[1], id+".json")); id == "" || err != nil {
			os.Exit(1)
		}
		os.Exit(envLeaseHelperExitCode)
	}
}

func TestEnvDownRefusesWhileAnotherProcessUsesTheEnvironment(t *testing.T) {
	t.Parallel()

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	store := envlease.NewStore(command.cfg)
	if _, err := store.Take(os.Getpid(), "/work/own", ""); err != nil {
		t.Fatalf("Take() error = %v", err)
	}
	if err := command.refuseIfInUse("down", false); err != nil {
		t.Fatalf("refuseIfInUse() with only its own lease error = %v", err)
	}

	if _, err := store.Take(otherRunningProcess(t), "/work/other", "dotnet test"); err != nil {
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

func TestEnvUpWaitsBeforeRecreatingAnEnvironmentOthersUse(t *testing.T) {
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

	var out bytes.Buffer
	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(&out, io.Discard, false)}
	if _, err := envlease.NewStore(command.cfg).Take(otherRunningProcess(t), "/work/other", "dotnet test"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}

	flags := envUpFlags{runtime: runtimeLocaltest, detach: true, devWorkflowEngine: true}
	result, err := command.tryLocaltestUp(
		context.Background(),
		envlocaltest.NewEnv(command.cfg, command.out, client),
		flags,
		envtypes.UpOptions{Detach: true, DevWorkflowEngine: true},
		newEnvChangeWaiter(command, command.out),
	)
	if err != nil {
		t.Fatalf("tryLocaltestUp() error = %v", err)
	}
	if result != nil {
		t.Fatalf("tryLocaltestUp() = %+v, want it to wait", result)
	}
	printed := out.String()
	if !strings.Contains(printed, "Waiting for 1 other process") || !strings.Contains(printed, "/work/other") {
		t.Fatalf("output = %q, want the process it waits for", printed)
	}
}

func TestEnvUseRunsTheCommandUnderALease(t *testing.T) {
	t.Parallel()

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	err := command.runUse(context.Background(), []string{
		"--", os.Args[0], envLeaseHelperRun, "--", "use", command.cfg.EnvLeasesDir(),
	})
	exitErr, ok := errors.AsType[exitCodeError](err)
	if !ok || exitErr.code != envLeaseHelperExitCode {
		t.Fatalf("runUse() error = %v, want exit code %d", err, envLeaseHelperExitCode)
	}

	leases, err := envlease.NewStore(command.cfg).Active()
	if err != nil {
		t.Fatalf("Active() error = %v", err)
	}
	if len(leases) != 0 {
		t.Fatalf("Active() after the command = %+v, want none", leases)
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
