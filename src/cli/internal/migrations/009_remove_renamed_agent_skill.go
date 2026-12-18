package migrations

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"

	"altinn.studio/studioctl/internal/config"
)

// renamedAgentSkill removes the altinn-studio-app-development Agent Skill from the user's coding-agent skill folders.
func (r *Runner) renamedAgentSkill(_ context.Context, _ *config.Config) error {
	home, err := r.homeDir()
	if err != nil {
		return fmt.Errorf("resolve home directory: %w", err)
	}
	var errs []error
	for _, harnessDir := range []string{".claude", ".agents"} {
		path := filepath.Join(home, harnessDir, "skills", "altinn-studio-app-development")
		if err := os.RemoveAll(path); err != nil {
			errs = append(errs, fmt.Errorf("remove renamed Agent Skill %s: %w", path, err))
		}
	}
	return errors.Join(errs...)
}
