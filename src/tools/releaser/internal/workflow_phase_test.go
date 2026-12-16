package internal_test

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"altinn.studio/releaser/internal"
	"altinn.studio/releaser/internal/version"
)

const phaseTestChangelog = `# Changelog

## [Unreleased]

## [v1.2.3] - 2025-01-01

### Added

- Test entry
`

func TestParseWorkflowPhase(t *testing.T) {
	t.Parallel()

	tests := map[string]struct {
		want    internal.WorkflowPhase
		wantErr bool
	}{
		"":        {want: internal.PhaseAll},
		"all":     {want: internal.PhaseAll},
		"build":   {want: internal.PhaseBuild},
		"publish": {want: internal.PhasePublish},
		"sign":    {wantErr: true},
	}
	for name, tt := range tests {
		t.Run(name, func(t *testing.T) {
			t.Parallel()
			got, err := internal.ParseWorkflowPhase(name)
			if (err != nil) != tt.wantErr {
				t.Fatalf("ParseWorkflowPhase(%q) error = %v, wantErr %v", name, err, tt.wantErr)
			}
			if got != tt.want {
				t.Fatalf("ParseWorkflowPhase(%q) = %q, want %q", name, got, tt.want)
			}
		})
	}
}

func TestNewWorkflow_RequiresSigningDirForPhase(t *testing.T) {
	t.Parallel()

	tests := map[string]struct {
		phase     internal.WorkflowPhase
		toSignDir string
		signedDir string
	}{
		"build without to-sign":   {phase: internal.PhaseBuild},
		"publish without signed":  {phase: internal.PhasePublish},
		"build with signed":       {phase: internal.PhaseBuild, toSignDir: "a", signedDir: "b"},
		"all with to-sign":        {phase: internal.PhaseAll, toSignDir: "a"},
		"all with signed":         {phase: internal.PhaseAll, signedDir: "b"},
		"publish with to-sign":    {phase: internal.PhasePublish, toSignDir: "a", signedDir: "b"},
		"unknown phase with dirs": {phase: internal.WorkflowPhase("sign"), toSignDir: "a"},
	}
	for name, tt := range tests {
		t.Run(name, func(t *testing.T) {
			t.Parallel()

			cfg := phaseTestConfig(t, tt.phase, t.TempDir())
			cfg.ToSignDir = tt.toSignDir
			cfg.SignedDir = tt.signedDir
			git := &fakeGit{currentBranch: "main", workingTreeClean: true}
			if _, err := internal.NewWorkflow(
				t.Context(), cfg, git, &fakeGH{}, &fakeSigningBuilder{}, internal.NopLogger{},
			); err == nil {
				t.Fatal("NewWorkflow() error = nil, want error")
			}
		})
	}
}

func TestWorkflow_Run_BuildPhaseStagesWithoutRelease(t *testing.T) {
	t.Parallel()

	outputDir := t.TempDir()
	writeFile(t, filepath.Join(outputDir, "stale.bin"), "stale")
	cfg := phaseTestConfig(t, internal.PhaseBuild, outputDir)
	cfg.ToSignDir = t.TempDir()

	builder := &fakeSigningBuilder{}
	gh := &fakeGH{}
	runPhaseWorkflow(t, cfg, gh, builder)

	if builder.stagedToSignDir != cfg.ToSignDir {
		t.Fatalf("Stage() toSignDir = %q, want %q", builder.stagedToSignDir, cfg.ToSignDir)
	}
	if builder.finished || builder.called {
		t.Fatal("build phase finished or fully built the release")
	}
	if gh.called {
		t.Fatal("build phase created a release")
	}
	if _, err := os.Stat(filepath.Join(outputDir, "stale.bin")); !os.IsNotExist(err) {
		t.Fatal("build phase kept a stale file in the output directory")
	}
}

func TestWorkflow_Run_PublishPhaseReleasesFinishedArtifacts(t *testing.T) {
	t.Parallel()

	outputDir := t.TempDir()
	build := phaseTestConfig(t, internal.PhaseBuild, outputDir)
	build.ToSignDir = t.TempDir()
	runPhaseWorkflow(t, build, &fakeGH{}, &fakeSigningBuilder{})
	staged := filepath.Join(outputDir, "staged.bin")
	writeFile(t, staged, "staged")
	cfg := phaseTestConfig(t, internal.PhasePublish, outputDir)
	cfg.SignedDir = t.TempDir()

	builder := &fakeSigningBuilder{}
	gh := &fakeGH{}
	runPhaseWorkflow(t, cfg, gh, builder)

	if _, err := os.Stat(staged); err != nil {
		t.Fatalf("publish phase removed the staged release: %v", err)
	}
	if builder.finishedSignedDir != cfg.SignedDir {
		t.Fatalf("Finish() signedDir = %q, want %q", builder.finishedSignedDir, cfg.SignedDir)
	}
	if builder.stagedToSignDir != "" || builder.called {
		t.Fatal("publish phase built the release again")
	}
	if len(gh.assets) != 1 || filepath.Base(gh.assets[0]) != "finished-asset" {
		t.Fatalf("assets = %v, want only the finished asset", gh.assets)
	}
}

func TestWorkflow_PublishCanRetryRejectedInputs(t *testing.T) {
	t.Parallel()

	output := t.TempDir()
	build := phaseTestConfig(t, internal.PhaseBuild, output)
	build.ToSignDir = t.TempDir()
	runPhaseWorkflow(t, build, &fakeGH{}, &fakeSigningBuilder{})

	cfg := phaseTestConfig(t, internal.PhasePublish, output)
	cfg.SignedDir = t.TempDir()
	git := &fakeGit{currentBranch: "main", remoteBranchExists: true, workingTreeClean: true}
	gh := &fakeGH{}
	builder := &fakeSigningBuilder{finishErr: os.ErrNotExist}
	workflow, err := internal.NewWorkflow(t.Context(), cfg, git, gh, builder, internal.NopLogger{})
	if err != nil {
		t.Fatal(err)
	}
	err = workflow.Run(t.Context())
	if !errors.Is(err, os.ErrNotExist) || !builder.finished || gh.called {
		t.Fatalf("expected Finish to reject missing files without publishing, got %v", err)
	}

	runPhaseWorkflow(t, cfg, gh, &fakeSigningBuilder{})
	if !gh.called {
		t.Fatal("retry did not publish")
	}
}

func TestWorkflow_PublishRejectsDifferentStagedRelease(t *testing.T) {
	t.Parallel()

	for _, change := range []string{"commit", "version", "missing metadata"} {
		t.Run(change, func(t *testing.T) {
			t.Parallel()
			output := t.TempDir()
			if change != "missing metadata" {
				build := phaseTestConfig(t, internal.PhaseBuild, output)
				build.ToSignDir = t.TempDir()
				runPhaseWorkflow(t, build, &fakeGH{}, &fakeSigningBuilder{})
			}

			cfg := phaseTestConfig(t, internal.PhasePublish, output)
			cfg.SignedDir = t.TempDir()
			git := &fakeGit{currentBranch: "main", remoteBranchExists: true, workingTreeClean: true}
			if change == "commit" {
				git.headCommit = "another-commit"
			}
			if change == "version" {
				cfg.Version = "v1.2.4"
				cfg.ChangelogPath = writeChangelog(t, strings.ReplaceAll(phaseTestChangelog, "v1.2.3", cfg.Version))
			}
			gh, builder := &fakeGH{}, &fakeSigningBuilder{}
			workflow, err := internal.NewWorkflow(t.Context(), cfg, git, gh, builder, internal.NopLogger{})
			if err != nil {
				t.Fatal(err)
			}
			err = workflow.Run(t.Context())
			if err == nil || !strings.Contains(err.Error(), "staged release") || builder.finished || gh.called {
				t.Fatalf("expected rejection before packing or publishing, got %v, finished=%t, published=%t",
					err, builder.finished, gh.called)
			}
		})
	}
}

func TestNewWorkflow_RejectsSigningIntoOutput(t *testing.T) {
	t.Parallel()

	parent := t.TempDir()
	output := filepath.Join(parent, "release")
	check := func(dir string) {
		t.Helper()
		cfg := phaseTestConfig(t, internal.PhaseBuild, output)
		cfg.ToSignDir = dir
		_, err := internal.NewWorkflow(
			t.Context(), cfg, &fakeGit{}, &fakeGH{}, &fakeSigningBuilder{}, internal.NopLogger{},
		)
		if err == nil || !strings.Contains(err.Error(), "signing directory must differ") {
			t.Fatalf("NewWorkflow() with signing directory %q returned %v", dir, err)
		}
	}
	check(output)
	alias := filepath.Join(t.TempDir(), "alias")
	if err := os.Symlink(parent, alias); err != nil {
		t.Skipf("cannot create symlink: %v", err)
	}
	check(filepath.Join(alias, "release"))
}

func TestWorkflow_Run_BuildPhaseNeedsSigningBuilder(t *testing.T) {
	t.Parallel()

	cfg := phaseTestConfig(t, internal.PhaseBuild, t.TempDir())
	cfg.ToSignDir = t.TempDir()
	git := &fakeGit{currentBranch: "main", remoteBranchExists: true, workingTreeClean: true}

	workflow, err := internal.NewWorkflow(t.Context(), cfg, git, &fakeGH{}, &fakeBuilder{}, internal.NopLogger{})
	if err != nil {
		t.Fatalf("NewWorkflow() error: %v", err)
	}
	err = workflow.Run(t.Context())
	if err == nil || !strings.Contains(err.Error(), "component cannot build in phases for signing") {
		t.Fatalf("workflow.Run() error = %v, want error for a builder that cannot sign", err)
	}
}

func phaseTestConfig(t *testing.T, phase internal.WorkflowPhase, outputDir string) internal.WorkflowConfig {
	t.Helper()
	return internal.WorkflowConfig{
		Component:     "studioctl",
		Version:       "v1.2.3",
		ChangelogPath: writeChangelog(t, phaseTestChangelog),
		OutputDir:     outputDir,
		RepoRoot:      os.TempDir(),
		Phase:         phase,
		Draft:         true,
	}
}

func runPhaseWorkflow(
	t *testing.T,
	cfg internal.WorkflowConfig,
	gh *fakeGH,
	builder internal.ComponentBuilder,
) {
	t.Helper()

	git := &fakeGit{currentBranch: "main", remoteBranchExists: true, workingTreeClean: true}
	workflow, err := internal.NewWorkflow(t.Context(), cfg, git, gh, builder, internal.NopLogger{})
	if err != nil {
		t.Fatalf("NewWorkflow() error: %v", err)
	}
	if err := workflow.Run(t.Context()); err != nil {
		t.Fatalf("workflow.Run() error: %v", err)
	}
}

type fakeSigningBuilder struct {
	finishErr         error
	stagedToSignDir   string
	finishedSignedDir string
	called            bool
	finished          bool
}

func (b *fakeSigningBuilder) Build(_ context.Context, _ *version.Version, _ string) ([]string, error) {
	b.called = true
	return nil, nil
}

func (b *fakeSigningBuilder) Stage(_ context.Context, _ *version.Version, _, toSignDir string) error {
	b.stagedToSignDir = toSignDir
	return nil
}

func (b *fakeSigningBuilder) Finish(
	_ context.Context,
	_ *version.Version,
	outputDir, signedDir string,
) ([]string, error) {
	b.finished = true
	if b.finishErr != nil {
		return nil, b.finishErr
	}
	b.finishedSignedDir = signedDir
	assetPath := filepath.Join(outputDir, "finished-asset")
	if err := os.WriteFile(assetPath, []byte("x"), 0o644); err != nil {
		return nil, fmt.Errorf("write finished asset: %w", err)
	}
	return []string{assetPath}, nil
}
