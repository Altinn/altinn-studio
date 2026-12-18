package migrations_test

import (
	"errors"
	"os"
	"path/filepath"
	"testing"

	"altinn.studio/studioctl/internal/migrations"
)

func TestRunRemovesRenamedAgentSkill(t *testing.T) {
	t.Parallel()

	cfg := testConfig(t)
	markOtherMigrationsApplied(t, cfg, "009-remove-renamed-agent-skill")
	home := t.TempDir()
	harnessDirs := []string{".claude", ".agents"}
	renamed := make([]string, 0, len(harnessDirs))
	for _, harnessDir := range harnessDirs {
		skills := filepath.Join(home, harnessDir, "skills")
		renamed = append(renamed, filepath.Join(skills, "altinn-studio-app-development"))
		for _, name := range []string{"altinn-studio-app-development", "personal-coding"} {
			if err := os.MkdirAll(filepath.Join(skills, name), 0o755); err != nil {
				t.Fatal(err)
			}
			if err := os.WriteFile(filepath.Join(skills, name, "SKILL.md"), []byte("---\n"), 0o600); err != nil {
				t.Fatal(err)
			}
		}
	}

	runner := migrations.NewRunner(migrations.WithHomeDir(func() (string, error) { return home, nil }))
	if err := runner.Run(t.Context(), cfg); err != nil {
		t.Fatalf("Run() error = %v", err)
	}
	for _, path := range renamed {
		if _, err := os.Stat(path); !errors.Is(err, os.ErrNotExist) {
			t.Fatalf("renamed skill %s stat error = %v, want not exist", path, err)
		}
	}
	for _, harnessDir := range harnessDirs {
		if _, err := os.Stat(filepath.Join(home, harnessDir, "skills", "personal-coding", "SKILL.md")); err != nil {
			t.Fatalf("other skill in %s removed: %v", harnessDir, err)
		}
	}
}

func TestRunWithoutRenamedAgentSkill(t *testing.T) {
	t.Parallel()

	cfg := testConfig(t)
	markOtherMigrationsApplied(t, cfg, "009-remove-renamed-agent-skill")
	home := t.TempDir()
	runner := migrations.NewRunner(migrations.WithHomeDir(func() (string, error) { return home, nil }))

	if err := runner.Run(t.Context(), cfg); err != nil {
		t.Fatalf("Run() error = %v", err)
	}
}
