// Package envlease records which processes use the local environment, so that env down, env reset and an env up
// that changes running containers do not pull it away from under them. A lease lasts as long as its process runs,
// so a crashed process holds nothing.
package envlease

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/osutil"
)

const leaseFileExt = ".json"

var (
	// ErrInUse is returned when other processes use the environment.
	ErrInUse = errors.New("the environment is in use")

	errNoLease = errors.New("no lease")
)

// Lease is one process using the environment.
type Lease struct {
	Started time.Time `json:"started"`
	Dir     string    `json:"dir"`
	PID     int       `json:"pid"`
}

// Store reads and writes the leases of one studioctl home.
type Store struct {
	dir      string
	lockPath string
}

// NewStore returns the store for cfg's home.
func NewStore(cfg *config.Config) *Store {
	return &Store{dir: cfg.EnvLeasesDir(), lockPath: cfg.EnvLockPath()}
}

// Lock takes the lock that commands hold while they decide whether to change the environment, and while they change
// it, so that a process cannot start using the environment while another stops it.
func (s *Store) Lock(ctx context.Context) (*osutil.FileLock, error) {
	if err := os.MkdirAll(filepath.Dir(s.lockPath), osutil.DirPermOwnerOnly); err != nil {
		return nil, fmt.Errorf("create environment lease directory: %w", err)
	}
	lock, err := osutil.AcquireFileLock(ctx, s.lockPath)
	if err != nil {
		return nil, fmt.Errorf("lock environment: %w", err)
	}
	return lock, nil
}

// Take records a lease for pid.
func (s *Store) Take(pid int, dir string) (Lease, error) {
	lease := Lease{Started: time.Now().UTC(), Dir: dir, PID: pid}
	if err := os.MkdirAll(s.dir, osutil.DirPermOwnerOnly); err != nil {
		return Lease{}, fmt.Errorf("create environment lease directory: %w", err)
	}
	data, err := json.Marshal(lease)
	if err != nil {
		return Lease{}, fmt.Errorf("encode environment lease: %w", err)
	}
	if err := osutil.WriteFileAtomic(s.path(pid), data, osutil.AtomicWriteOptions{
		Perm:      osutil.FilePermDefault,
		OwnerOnly: false,
	}); err != nil {
		return Lease{}, fmt.Errorf("write environment lease: %w", err)
	}
	return lease, nil
}

// Active returns the leases whose process still runs, oldest first, and removes the others.
func (s *Store) Active() ([]Lease, error) {
	entries, err := os.ReadDir(s.dir)
	if errors.Is(err, os.ErrNotExist) {
		return nil, nil
	}
	if err != nil {
		return nil, fmt.Errorf("read environment leases: %w", err)
	}

	var leases []Lease
	for _, entry := range entries {
		if entry.IsDir() || filepath.Ext(entry.Name()) != leaseFileExt {
			continue
		}
		path := filepath.Join(s.dir, entry.Name())
		lease, err := read(path)
		if errors.Is(err, errNoLease) {
			continue
		}
		if err != nil {
			return nil, err
		}
		running, err := osutil.ProcessRunning(lease.PID)
		if err != nil {
			return nil, fmt.Errorf("check environment lease process %d: %w", lease.PID, err)
		}
		if !running {
			if err := osutil.RemoveIfExists(path); err != nil {
				return nil, fmt.Errorf("remove ended environment lease: %w", err)
			}
			continue
		}
		leases = append(leases, lease)
	}
	slices.SortFunc(leases, func(a, b Lease) int { return a.Started.Compare(b.Started) })
	return leases, nil
}

// read returns the lease at path, or errNoLease when there is none.
func read(path string) (Lease, error) {
	var lease Lease
	//nolint:gosec // G304: path is inside the studioctl home's lease directory.
	data, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		return lease, errNoLease
	}
	if err != nil {
		return lease, fmt.Errorf("read environment lease: %w", err)
	}
	if err := json.Unmarshal(data, &lease); err != nil {
		// Leases are written atomically, so this is no half-written one. Ignore it rather than block every
		// command on a file that no running process holds.
		return lease, errNoLease
	}
	return lease, nil
}

// Others returns the leases not held by the processes in own.
func Others(leases []Lease, own ...int) []Lease {
	var others []Lease
	for _, lease := range leases {
		if !slices.Contains(own, lease.PID) {
			others = append(others, lease)
		}
	}
	return others
}

// Describe returns a line naming what holds lease.
func Describe(lease Lease) string {
	return fmt.Sprintf("pid %d in %s for %s", lease.PID, lease.Dir, time.Since(lease.Started).Round(time.Second))
}

// Refuse returns ErrInUse, naming the processes, when processes other than own use the environment. command is the
// studioctl command that --force makes go ahead, such as "env down".
func (s *Store) Refuse(command string, own ...int) error {
	leases, err := s.Active()
	if err != nil {
		return err
	}
	others := Others(leases, own...)
	if len(others) == 0 {
		return nil
	}
	var holders strings.Builder
	for _, lease := range others {
		holders.WriteString("\n  " + Describe(lease))
	}
	return fmt.Errorf(
		"%w by %s, so it is left as it is; '%s %s --force' would pull it away from them%s",
		ErrInUse, processCount(len(others)), osutil.CurrentBin(), command, holders.String(),
	)
}

func (s *Store) path(pid int) string {
	return filepath.Join(s.dir, strconv.Itoa(pid)+leaseFileExt)
}

func processCount(n int) string {
	if n == 1 {
		return "1 other process"
	}
	return fmt.Sprintf("%d other processes", n)
}
