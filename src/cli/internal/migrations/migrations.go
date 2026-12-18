// Package migrations runs idempotent studioctl home migrations during install and update.
package migrations

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"

	"altinn.studio/devenv/pkg/container"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/osutil"
)

const stateFileName = "migrations.json"

var (
	// ErrConfigRequired is returned when migrations are run without config.
	ErrConfigRequired = errors.New("config is required")
	// ErrMigrationIDRequired is returned when a migration has no stable ID.
	ErrMigrationIDRequired = errors.New("migration id is required")
	// ErrMigrationApplyRequired is returned when a migration has no apply function.
	ErrMigrationApplyRequired = errors.New("migration apply function is required")
)

// Migration is one idempotent change to the studioctl home/data layout.
type Migration struct {
	Up func(context.Context, *config.Config) error
	ID string
}

type stateFile struct {
	Applied []string `json:"applied"`
}

// Runner applies migrations with injectable process dependencies.
type Runner struct {
	containerClient func(context.Context) (container.ContainerClient, error)
	homeDir         func() (string, error)
	stderr          io.Writer
	stdout          io.Writer
}

// RunnerOption configures a migration runner.
type RunnerOption func(*Runner)

// Run applies all pending migrations.
func Run(ctx context.Context, cfg *config.Config) error {
	return NewRunner().Run(ctx, cfg)
}

// RunAll applies the provided migrations.
func RunAll(ctx context.Context, cfg *config.Config, migrations []Migration) error {
	return NewRunner().RunAll(ctx, cfg, migrations)
}

// Baseline records every migration shipped in the installed release as applied.
func Baseline(cfg *config.Config) error {
	return NewRunner().Baseline(cfg)
}

// NewRunner creates a migration runner with production defaults.
func NewRunner(opts ...RunnerOption) *Runner {
	runner := &Runner{
		containerClient: container.Detect,
		homeDir:         os.UserHomeDir,
		stderr:          io.Discard,
		stdout:          io.Discard,
	}
	for _, opt := range opts {
		opt(runner)
	}
	return runner
}

// WithContainerClient sets the container client factory used by migrations.
func WithContainerClient(client func(context.Context) (container.ContainerClient, error)) RunnerOption {
	return func(r *Runner) {
		r.containerClient = client
	}
}

// WithHomeDir sets the function that returns the user's home directory.
func WithHomeDir(homeDir func() (string, error)) RunnerOption {
	return func(r *Runner) {
		r.homeDir = homeDir
	}
}

// WithOutput sets stdout and stderr used by migrations.
func WithOutput(stdout, stderr io.Writer) RunnerOption {
	return func(r *Runner) {
		r.stdout = stdout
		r.stderr = stderr
	}
}

// Run applies all pending registered migrations.
func (r *Runner) Run(ctx context.Context, cfg *config.Config) error {
	return r.RunAll(ctx, cfg, r.RegisteredMigrations())
}

// Baseline records the registered migrations without running them.
func (r *Runner) Baseline(cfg *config.Config) error {
	if cfg == nil {
		return ErrConfigRequired
	}
	state, err := readState(cfg)
	if err != nil {
		return err
	}
	applied := appliedSet(state.Applied)
	for _, migration := range r.RegisteredMigrations() {
		if migration.ID == "" {
			return ErrMigrationIDRequired
		}
		if !applied[migration.ID] {
			state.Applied = append(state.Applied, migration.ID)
			applied[migration.ID] = true
		}
	}
	return writeState(cfg, state)
}

// RunAll applies the provided migrations.
func (r *Runner) RunAll(ctx context.Context, cfg *config.Config, migrations []Migration) error {
	if len(migrations) == 0 {
		return nil
	}
	if cfg == nil {
		return ErrConfigRequired
	}

	state, err := readState(cfg)
	if err != nil {
		return err
	}
	applied := appliedSet(state.Applied)

	for _, migration := range migrations {
		if migration.ID == "" {
			return ErrMigrationIDRequired
		}
		if migration.Up == nil {
			return fmt.Errorf("%w: %s", ErrMigrationApplyRequired, migration.ID)
		}
		if applied[migration.ID] {
			continue
		}
		if err := migration.Up(ctx, cfg); err != nil {
			return fmt.Errorf("apply migration %q: %w", migration.ID, err)
		}
		state.Applied = append(state.Applied, migration.ID)
		applied[migration.ID] = true
		if err := writeState(cfg, state); err != nil {
			return err
		}
	}

	return nil
}

func appliedSet(ids []string) map[string]bool {
	applied := make(map[string]bool, len(ids))
	for _, id := range ids {
		applied[id] = true
	}
	return applied
}

func readState(cfg *config.Config) (stateFile, error) {
	path := statePath(cfg)
	//nolint:gosec // G304: path is derived from the resolved studioctl home directory.
	raw, err := os.ReadFile(path)
	if err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return stateFile{Applied: nil}, nil
		}
		return stateFile{}, fmt.Errorf("read migration state: %w", err)
	}

	var state stateFile
	if err := json.Unmarshal(raw, &state); err != nil {
		return stateFile{}, fmt.Errorf("decode migration state: %w", err)
	}
	return state, nil
}

func writeState(cfg *config.Config, state stateFile) error {
	path := statePath(cfg)
	if err := os.MkdirAll(filepath.Dir(path), osutil.DirPermDefault); err != nil {
		return fmt.Errorf("create migration state directory: %w", err)
	}

	raw, err := json.MarshalIndent(state, "", "  ")
	if err != nil {
		return fmt.Errorf("encode migration state: %w", err)
	}

	tmpPath := path + ".tmp"
	if err := os.WriteFile(tmpPath, append(raw, '\n'), osutil.FilePermDefault); err != nil {
		return fmt.Errorf("write migration state temp file: %w", err)
	}
	if err := os.Rename(tmpPath, path); err != nil {
		removeErr := os.Remove(tmpPath)
		if removeErr != nil && !errors.Is(removeErr, os.ErrNotExist) {
			return errors.Join(
				fmt.Errorf("replace migration state: %w", err),
				fmt.Errorf("remove migration state temp file: %w", removeErr),
			)
		}
		return fmt.Errorf("replace migration state: %w", err)
	}
	return nil
}

func statePath(cfg *config.Config) string {
	return filepath.Join(cfg.Home, stateFileName)
}
