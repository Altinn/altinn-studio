package cmd

import (
	"bytes"
	"context"
	"errors"
	"flag"
	"io"
	"os"
	"os/exec"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"altinn.studio/devenv/pkg/container/mock"
	containertypes "altinn.studio/devenv/pkg/container/types"
	containerbackend "altinn.studio/devenv/pkg/resource/executor/container"
	envtypes "altinn.studio/studioctl/internal/cmd/env"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/cmd/env/localtest/components"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/envlease"
	"altinn.studio/studioctl/internal/osutil"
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

func TestEnvDownOnAStoppedEnvironmentGoesAheadWhileOthersUseIt(t *testing.T) {
	t.Parallel()

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	command.cfg.Images = config.DefaultImages()
	if _, err := envlease.NewStore(command.cfg).Take(otherRunningProcess(t), "/work/other"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}

	stopped := envlocaltest.NewEnv(command.cfg, command.out, mock.New())
	if err := command.refuseIfExistingInUse(context.Background(), stopped, "down", false); err != nil {
		t.Fatalf("refuseIfExistingInUse() on a stopped environment error = %v", err)
	}
	running := envlocaltest.NewEnv(command.cfg, command.out, runningLocaltestClient())
	err := command.refuseIfExistingInUse(context.Background(), running, "down", false)
	if !errors.Is(err, errEnvironmentInUse) {
		t.Fatalf("refuseIfExistingInUse() on a running environment error = %v, want %v", err, errEnvironmentInUse)
	}
}

// runningLocaltestClient returns a container client on which only the localtest container exists, and runs.
func runningLocaltestClient() *mock.Client {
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
	return client
}

func TestEnvUpRefusesToChangeAnEnvironmentOthersUse(t *testing.T) {
	t.Parallel()

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	if _, err := envlease.NewStore(command.cfg).Take(otherRunningProcess(t), "/work/other"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}

	err := command.runLocaltestUp(context.Background(), runningLocaltestClient(), envUpFlags{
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

func TestEnvUpHoldsTheLockUntilItsContainersRun(t *testing.T) {
	t.Parallel()

	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
	env := envlocaltest.NewEnv(command.cfg, command.out, mock.New())
	release, err := command.lockAndPreflight(context.Background(), env, envtypes.UpOptions{}, false)
	if err != nil {
		t.Fatalf("lockAndPreflight() error = %v", err)
	}

	waitCtx, cancel := context.WithTimeout(context.Background(), 300*time.Millisecond)
	defer cancel()
	if lock, lockErr := osutil.AcquireFileLock(waitCtx, command.cfg.EnvLockPath()); lockErr == nil {
		closeLock(command.out, lock)
		t.Fatal("AcquireFileLock() succeeded while env up held the lock")
	}

	release()
	lock, err := osutil.AcquireFileLock(context.Background(), command.cfg.EnvLockPath())
	if err != nil {
		t.Fatalf("AcquireFileLock() after release error = %v", err)
	}
	closeLock(command.out, lock)
}

func TestEnvUpResetsWorkflowEngineDataOnlyWhenNoOneElseUsesTheEnvironment(t *testing.T) {
	t.Parallel()

	for _, tc := range []struct {
		client     *mock.Client
		name       string
		wantResets int32
	}{
		{name: "running", client: runningLocaltestClient(), wantResets: 0},
		{name: "not started", client: mock.New(), wantResets: 1},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(io.Discard, io.Discard, false)}
			command.cfg.Images = config.DefaultImages()
			if err := envlocaltest.ScheduleWorkflowEngineDataReset(command.cfg.DataDir); err != nil {
				t.Fatalf("ScheduleWorkflowEngineDataReset() error = %v", err)
			}
			if _, err := envlease.NewStore(command.cfg).Take(otherRunningProcess(t), "/work/other"); err != nil {
				t.Fatalf("Take() error = %v", err)
			}
			var resets atomic.Int32
			tc.client.VolumeRemoveFunc = func(context.Context, string, bool) error {
				resets.Add(1)
				return nil
			}

			env := envlocaltest.NewEnv(command.cfg, command.out, tc.client)
			release, err := command.lockAndPreflight(context.Background(), env, envtypes.UpOptions{}, false)
			if err == nil {
				release()
			}
			if tc.wantResets == 0 && !errors.Is(err, errEnvironmentInUse) {
				t.Fatalf("lockAndPreflight() error = %v, want %v", err, errEnvironmentInUse)
			}
			if tc.wantResets > 0 && err != nil {
				t.Fatalf("lockAndPreflight() error = %v", err)
			}
			if resets.Load() != tc.wantResets {
				t.Fatalf("workflow-engine data was reset %d times, want %d", resets.Load(), tc.wantResets)
			}
		})
	}
}

func TestInterruptedForegroundEnvLeavesTheEnvironmentToOthers(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	command := &EnvCommand{cfg: testEnvCommandConfig(t), out: ui.NewOutput(&out, io.Discard, false)}
	stops := 0
	stop := func(context.Context) error {
		stops++
		return nil
	}

	if err := command.stopUnlessInUse(context.Background(), stop); err != nil || stops != 1 {
		t.Fatalf("stopUnlessInUse() with no other users = %v, stops = %d; want it stopped", err, stops)
	}

	if _, err := envlease.NewStore(command.cfg).Take(otherRunningProcess(t), "/work/other"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}
	if err := command.stopUnlessInUse(context.Background(), stop); err != nil || stops != 1 {
		t.Fatalf("stopUnlessInUse() with another user = %v, stops = %d; want it left running", err, stops)
	}
	if !strings.Contains(out.String(), "/work/other") {
		t.Fatalf("output = %q, want the other process named", out.String())
	}
}
