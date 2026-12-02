// Package envlease records which processes use the local environment, so that env down, env reset and an env up
// that recreates containers do not pull it away from under them. A lease lasts as long as its process runs, so a
// crashed process holds nothing.
package envlease

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/osutil"
)

// EnvVar names the lease of the process that started this one, as env use sets it for its command.
const EnvVar = "STUDIOCTL_ENV_LEASE"

var errNoLease = errors.New("no lease")

const (
	leaseFileExt = ".json"
	idBytes      = 8
)

// Lease is one process using the environment.
type Lease struct {
	Started time.Time `json:"started"`
	ID      string    `json:"id"`
	Dir     string    `json:"dir"`
	Command string    `json:"command"`
	PID     int       `json:"pid"`
	// Waiting is set while the process waits for others to finish before it recreates the environment.
	Waiting bool `json:"waiting,omitempty"`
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
// it, so that two commands never both find the environment free.
func (s *Store) Lock(ctx context.Context) (*osutil.FileLock, error) {
	lock, err := osutil.AcquireFileLock(ctx, s.lockPath)
	if err != nil {
		return nil, fmt.Errorf("lock environment: %w", err)
	}
	return lock, nil
}

// Take records a lease for pid.
func (s *Store) Take(pid int, dir, command string) (Lease, error) {
	id, err := newID()
	if err != nil {
		return Lease{}, err
	}
	lease := Lease{
		Started: time.Now().UTC(),
		ID:      id,
		Dir:     dir,
		Command: command,
		PID:     pid,
		Waiting: false,
	}
	if err := s.write(lease); err != nil {
		return Lease{}, err
	}
	return lease, nil
}

// Release removes the lease with id.
func (s *Store) Release(id string) error {
	if err := osutil.RemoveIfExists(s.path(id)); err != nil {
		return fmt.Errorf("release environment lease: %w", err)
	}
	return nil
}

// SetWaiting marks the leases with ids as waiting or not.
func (s *Store) SetWaiting(ids []string, waiting bool) error {
	for _, id := range ids {
		lease, err := s.read(s.path(id))
		if errors.Is(err, errNoLease) {
			continue
		}
		if err != nil {
			return err
		}
		if lease.Waiting == waiting {
			continue
		}
		lease.Waiting = waiting
		if err := s.write(lease); err != nil {
			return err
		}
	}
	return nil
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
		lease, err := s.read(path)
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
	slices.SortFunc(leases, compareAge)
	return leases, nil
}

// read returns the lease at path, or errNoLease when there is none.
func (s *Store) read(path string) (Lease, error) {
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

func (s *Store) write(lease Lease) error {
	if err := os.MkdirAll(s.dir, osutil.DirPermDefault); err != nil {
		return fmt.Errorf("create environment lease directory: %w", err)
	}
	data, err := json.Marshal(lease)
	if err != nil {
		return fmt.Errorf("encode environment lease: %w", err)
	}
	if err := osutil.WriteFileAtomic(s.path(lease.ID), data, osutil.AtomicWriteOptions{
		Perm:      osutil.FilePermDefault,
		OwnerOnly: false,
	}); err != nil {
		return fmt.Errorf("write environment lease: %w", err)
	}
	return nil
}

func (s *Store) path(id string) string {
	return filepath.Join(s.dir, id+leaseFileExt)
}

// Owner identifies the leases that belong to the running command: the one env use passed down, and the ones held
// for this process or the process that started it.
type Owner struct {
	IDs  []string
	PIDs []int
}

// CurrentOwner returns the owner for this process.
func CurrentOwner() Owner {
	var ids []string
	if id := strings.TrimSpace(os.Getenv(EnvVar)); id != "" {
		ids = append(ids, id)
	}
	return Owner{IDs: ids, PIDs: []int{os.Getpid(), os.Getppid()}}
}

// Owns reports whether lease belongs to o.
func (o Owner) Owns(lease Lease) bool {
	return slices.Contains(o.IDs, lease.ID) || slices.Contains(o.PIDs, lease.PID)
}

// Split separates leases into o's own and everyone else's.
func (o Owner) Split(leases []Lease) (own, others []Lease) {
	for _, lease := range leases {
		if o.Owns(lease) {
			own = append(own, lease)
		} else {
			others = append(others, lease)
		}
	}
	return own, others
}

// Blockers returns the leases that o must wait for before it recreates the environment. A process that uses the
// environment blocks. One that is itself waiting blocks only if it took its lease first, so two waiting processes
// do not wait for each other: the older goes first.
func (o Owner) Blockers(leases []Lease) []Lease {
	own, others := o.Split(leases)
	var oldestOwn *Lease
	if len(own) > 0 {
		oldestOwn = &own[0]
		for i := range own {
			if compareAge(own[i], *oldestOwn) < 0 {
				oldestOwn = &own[i]
			}
		}
	}

	var blockers []Lease
	for _, lease := range others {
		if !lease.Waiting || oldestOwn == nil || compareAge(lease, *oldestOwn) < 0 {
			blockers = append(blockers, lease)
		}
	}
	return blockers
}

// IDs returns the ids of leases.
func IDs(leases []Lease) []string {
	ids := make([]string, 0, len(leases))
	for _, lease := range leases {
		ids = append(ids, lease.ID)
	}
	return ids
}

// Describe returns a line naming what holds lease.
func Describe(lease Lease) string {
	line := fmt.Sprintf("pid %d in %s for %s", lease.PID, lease.Dir, time.Since(lease.Started).Round(time.Second))
	if lease.Command != "" {
		line += ": " + lease.Command
	}
	return line
}

func compareAge(a, b Lease) int {
	if c := a.Started.Compare(b.Started); c != 0 {
		return c
	}
	return strings.Compare(a.ID, b.ID)
}

func newID() (string, error) {
	buf := make([]byte, idBytes)
	if _, err := rand.Read(buf); err != nil {
		return "", fmt.Errorf("generate environment lease id: %w", err)
	}
	return hex.EncodeToString(buf), nil
}
