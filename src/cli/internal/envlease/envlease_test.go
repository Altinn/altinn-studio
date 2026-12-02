package envlease_test

import (
	"os"
	"os/exec"
	"testing"
	"time"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/envlease"
)

func TestActiveRemovesLeasesOfEndedProcesses(t *testing.T) {
	t.Parallel()

	store := envlease.NewStore(&config.Config{Home: t.TempDir()})
	if _, err := store.Take(os.Getpid(), "/work/a"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}
	ended := endedPID(t)
	if _, err := store.Take(ended, "/work/b"); err != nil {
		t.Fatalf("Take() error = %v", err)
	}

	for range 2 {
		leases, err := store.Active()
		if err != nil {
			t.Fatalf("Active() error = %v", err)
		}
		if len(leases) != 1 || leases[0].PID != os.Getpid() {
			t.Fatalf("Active() = %+v, want only the lease of pid %d", leases, os.Getpid())
		}
	}
}

func TestOthers(t *testing.T) {
	t.Parallel()

	leases := []envlease.Lease{
		{Started: time.Time{}, Dir: "/work", PID: 100},
		{Started: time.Time{}, Dir: "/work", PID: 200},
		{Started: time.Time{}, Dir: "/work", PID: 300},
	}

	others := envlease.Others(leases, 100, 200)
	if len(others) != 1 || others[0].PID != 300 {
		t.Fatalf("Others() = %+v, want only pid 300", others)
	}
}

// endedPID returns the pid of a process that has exited.
func endedPID(t *testing.T) int {
	t.Helper()

	cmd := exec.CommandContext(t.Context(), os.Args[0], "-test.run=^$")
	if err := cmd.Run(); err != nil {
		t.Fatalf("run short process: %v", err)
	}
	return cmd.Process.Pid
}
