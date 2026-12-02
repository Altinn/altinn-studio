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
	alive, err := store.Take(os.Getpid(), "/work/a", "dotnet test")
	if err != nil {
		t.Fatalf("Take() error = %v", err)
	}
	if _, takeErr := store.Take(endedPID(t), "/work/b", "dotnet test"); takeErr != nil {
		t.Fatalf("Take() error = %v", takeErr)
	}

	leases, err := store.Active()
	if err != nil {
		t.Fatalf("Active() error = %v", err)
	}
	if len(leases) != 1 || leases[0].ID != alive.ID {
		t.Fatalf("Active() = %+v, want only %s", leases, alive.ID)
	}

	if releaseErr := store.Release(alive.ID); releaseErr != nil {
		t.Fatalf("Release() error = %v", releaseErr)
	}
	leases, err = store.Active()
	if err != nil {
		t.Fatalf("Active() error = %v", err)
	}
	if len(leases) != 0 {
		t.Fatalf("Active() after Release = %+v, want none", leases)
	}
}

func TestSetWaitingIsRecorded(t *testing.T) {
	t.Parallel()

	store := envlease.NewStore(&config.Config{Home: t.TempDir()})
	lease, err := store.Take(os.Getpid(), "/work/a", "")
	if err != nil {
		t.Fatalf("Take() error = %v", err)
	}
	if waitErr := store.SetWaiting([]string{lease.ID, "gone"}, true); waitErr != nil {
		t.Fatalf("SetWaiting() error = %v", waitErr)
	}

	leases, err := store.Active()
	if err != nil {
		t.Fatalf("Active() error = %v", err)
	}
	if len(leases) != 1 || !leases[0].Waiting {
		t.Fatalf("Active() = %+v, want one waiting lease", leases)
	}
}

func TestBlockers(t *testing.T) {
	t.Parallel()

	start := time.Date(2026, 12, 2, 10, 0, 0, 0, time.UTC)
	older := lease("older", 100, start, false)
	own := lease("own", 200, start.Add(time.Minute), false)
	younger := lease("younger", 300, start.Add(2*time.Minute), false)
	owner := envlease.Owner{IDs: []string{"own"}, PIDs: nil}

	tests := []struct {
		owner  envlease.Owner
		name   string
		leases []envlease.Lease
		want   []string
	}{
		{
			name:   "a process using the environment blocks",
			owner:  owner,
			leases: []envlease.Lease{own, younger},
			want:   []string{"younger"},
		},
		{
			name:   "a younger waiting process does not block",
			owner:  owner,
			leases: []envlease.Lease{own, waiting(younger)},
			want:   nil,
		},
		{
			name:   "an older waiting process goes first",
			owner:  owner,
			leases: []envlease.Lease{waiting(older), own},
			want:   []string{"older"},
		},
		{
			name:   "without a lease of its own every other process blocks",
			owner:  envlease.Owner{IDs: nil, PIDs: []int{999}},
			leases: []envlease.Lease{waiting(older), younger},
			want:   []string{"older", "younger"},
		},
		{
			name:   "a lease held for the parent process is its own",
			owner:  envlease.Owner{IDs: nil, PIDs: []int{200}},
			leases: []envlease.Lease{own},
			want:   nil,
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			got := envlease.IDs(tt.owner.Blockers(tt.leases))
			if len(got) != len(tt.want) {
				t.Fatalf("Blockers() = %v, want %v", got, tt.want)
			}
			for i := range got {
				if got[i] != tt.want[i] {
					t.Fatalf("Blockers() = %v, want %v", got, tt.want)
				}
			}
		})
	}
}

func lease(id string, pid int, started time.Time, isWaiting bool) envlease.Lease {
	return envlease.Lease{
		Started: started,
		ID:      id,
		Dir:     "/work",
		Command: "",
		PID:     pid,
		Waiting: isWaiting,
	}
}

func waiting(l envlease.Lease) envlease.Lease {
	l.Waiting = true
	return l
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
