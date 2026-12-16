package internal

import (
	"context"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"

	"altinn.studio/releaser/internal/changelog"
	"altinn.studio/releaser/internal/perm"
	"altinn.studio/releaser/internal/version"
)

// Workflow errors.
var (
	ErrChangelogMissing      = errors.New("changelog version section not found")
	ErrBuildFailed           = errors.New("build failed")
	ErrReleaseBranchMissing  = errors.New("release branch does not exist for stable release")
	errStagedReleaseMismatch = errors.New("staged release does not match the current tag and commit")
	errReleaseTargetMissing  = errors.New("release target commit is empty")
)

// WorkflowPhase selects the part of the release workflow to run. The build and publish phases let a release run
// in separate jobs, with a job between them that signs files.
type WorkflowPhase string

const (
	// PhaseAll builds and publishes the release in one run.
	PhaseAll WorkflowPhase = ""
	// PhaseBuild validates the release and stages its artifacts, with the files to sign copied out.
	PhaseBuild WorkflowPhase = "build"
	// PhasePublish validates the release again, finishes the staged artifacts with the signed files and publishes.
	PhasePublish WorkflowPhase = "publish"
)

// ParseWorkflowPhase parses a phase name as the -phase flag takes it.
func ParseWorkflowPhase(name string) (WorkflowPhase, error) {
	switch name {
	case "", "all":
		return PhaseAll, nil
	case string(PhaseBuild):
		return PhaseBuild, nil
	case string(PhasePublish):
		return PhasePublish, nil
	default:
		return PhaseAll, fmt.Errorf("%w: %s", errWorkflowPhaseInvalid, name)
	}
}

// WorkflowConfig configures the release workflow.
type WorkflowConfig struct {
	Component             string        // Required: component name (e.g., "studioctl")
	Version               string        // Required: version to release (e.g., "v1.0.0")
	ChangelogPath         string        // Optional: override component's default changelog path
	OutputDir             string        // Directory for build artifacts (default: build/release)
	RepoRoot              string        // Repository root directory (for gh CLI, default: ../..)
	Phase                 WorkflowPhase // Part of the workflow to run (default: all of it)
	ToSignDir             string        // Build phase: directory to copy the files to sign to
	SignedDir             string        // Publish phase: directory with the signed files
	DryRun                bool          // If true, validate but don't create tags/branches/releases
	Draft                 bool          // If true, create release as draft
	UnsafeSkipBranchCheck bool          // If true, skip branch validation (for testing)
}

// Workflow orchestrates the release process.
type Workflow struct {
	git              GitRunner
	gh               GitHubRunner
	builder          ComponentBuilder // optional: overrides component's builder for testing
	log              Logger
	component        *Component
	tag              *Tag
	changelogContent string
	parsedChangelog  *changelog.Changelog
	artifacts        []string
	topology         RepositoryTopology
	config           WorkflowConfig
}

// NewWorkflow creates a new Workflow instance.
// The builder parameter is optional - if nil, uses the component's builder.
func NewWorkflow(
	ctx context.Context,
	config WorkflowConfig,
	git GitRunner,
	gh GitHubRunner,
	builder ComponentBuilder,
	log Logger,
) (*Workflow, error) {
	if config.Component == "" {
		return nil, errComponentRequired
	}
	if config.Version == "" {
		return nil, errReleaseVersionRequired
	}

	comp, err := GetComponent(config.Component)
	if err != nil {
		return nil, fmt.Errorf("get component: %w", err)
	}

	config.Version = normalizeVersionPrefix(config.Version)
	if _, parseErr := version.Parse(config.Version); parseErr != nil {
		return nil, fmt.Errorf("parse version: %w", parseErr)
	}

	if config.ChangelogPath == "" {
		config.ChangelogPath = comp.ChangelogPath
	}

	if config.RepoRoot == "" {
		root, rootErr := git.RepoRoot(ctx)
		if rootErr != nil {
			return nil, fmt.Errorf("get repo root: %w", rootErr)
		}
		config.RepoRoot = root
	}

	if config.OutputDir == "" {
		config.OutputDir = filepath.Join(config.RepoRoot, "build", "release")
	} else if !filepath.IsAbs(config.OutputDir) {
		config.OutputDir = filepath.Join(config.RepoRoot, config.OutputDir)
	}
	if normalizeErr := normalizeAndValidatePaths(&config); normalizeErr != nil {
		return nil, normalizeErr
	}
	if signingErr := normalizeSigningDirs(&config); signingErr != nil {
		return nil, signingErr
	}
	gh.SetWorkdir(config.RepoRoot)
	topology, err := discoverRepositoryTopology(ctx, git, gh)
	if err != nil {
		return nil, fmt.Errorf("discover repository topology: %w", err)
	}

	return &Workflow{
		config:           config,
		git:              git,
		gh:               gh,
		builder:          builder,
		log:              log,
		component:        comp,
		tag:              nil,
		changelogContent: "",
		parsedChangelog:  nil,
		artifacts:        nil,
		topology:         topology,
	}, nil
}

func normalizeAndValidatePaths(config *WorkflowConfig) error {
	repoRoot, err := filepath.Abs(config.RepoRoot)
	if err != nil {
		return fmt.Errorf("resolve repo root path: %w", err)
	}
	outputDir, err := filepath.Abs(config.OutputDir)
	if err != nil {
		return fmt.Errorf("resolve output dir path: %w", err)
	}

	repoRoot = filepath.Clean(repoRoot)
	outputDir = filepath.Clean(outputDir)

	resolvedRepoRoot, err := filepath.EvalSymlinks(repoRoot)
	if err != nil {
		return fmt.Errorf("resolve repo root symlinks: %w", err)
	}
	resolvedOutputDir, err := resolvePathWithExistingParent(outputDir)
	if err != nil {
		return fmt.Errorf("resolve output dir symlinks: %w", err)
	}

	rel, err := filepath.Rel(resolvedRepoRoot, resolvedOutputDir)
	if err != nil {
		return fmt.Errorf("evaluate output dir path: %w", err)
	}
	if rel == "." || rel == ".." || strings.HasPrefix(rel, ".."+string(filepath.Separator)) {
		return fmt.Errorf("%w: %s", errUnsafeCleanDirPath, config.OutputDir)
	}

	config.RepoRoot = resolvedRepoRoot
	config.OutputDir = resolvedOutputDir
	return nil
}

// normalizeSigningDirs checks that the phase has the signing directory it needs, and makes it absolute, since the
// builder may run its build tools from another directory.
func normalizeSigningDirs(config *WorkflowConfig) error {
	var dir *string
	switch config.Phase {
	case PhaseAll:
		if config.ToSignDir != "" || config.SignedDir != "" {
			return errSigningDirUnexpected
		}
		return nil
	case PhaseBuild:
		dir = &config.ToSignDir
		if config.ToSignDir == "" {
			return errToSignDirRequired
		}
		if config.SignedDir != "" {
			return errSigningDirUnexpected
		}
	case PhasePublish:
		dir = &config.SignedDir
		if config.SignedDir == "" {
			return errSignedDirRequired
		}
		if config.ToSignDir != "" {
			return errSigningDirUnexpected
		}
	default:
		return fmt.Errorf("%w: %s", errWorkflowPhaseInvalid, config.Phase)
	}

	abs, err := filepath.Abs(*dir)
	if err != nil {
		return fmt.Errorf("resolve signing directory: %w", err)
	}
	resolved, err := resolvePathWithExistingParent(abs)
	if err != nil {
		return fmt.Errorf("resolve signing directory: %w", err)
	}
	if resolved == config.OutputDir {
		return errSigningDirIsOutput
	}
	*dir = abs
	return nil
}

func resolvePathWithExistingParent(path string) (string, error) {
	path = filepath.Clean(path)
	current := path
	missingParts := make([]string, 0, 4)

	for {
		_, err := os.Lstat(current)
		if err == nil {
			resolvedCurrent, evalErr := filepath.EvalSymlinks(current)
			if evalErr != nil {
				return "", fmt.Errorf("eval symlinks for %s: %w", current, evalErr)
			}
			resolved := resolvedCurrent
			for _, missingPart := range slices.Backward(missingParts) {
				resolved = filepath.Join(resolved, missingPart)
			}
			return filepath.Clean(resolved), nil
		}
		if !os.IsNotExist(err) {
			return "", fmt.Errorf("stat %s: %w", current, err)
		}

		parent := filepath.Dir(current)
		if parent == current {
			return "", fmt.Errorf("%w: %s", errNoExistingParentPath, path)
		}

		missingParts = append(missingParts, filepath.Base(current))
		current = parent
	}
}

// Run executes the release workflow.
func (w *Workflow) Run(ctx context.Context) error {
	if err := w.validateRelease(ctx); err != nil {
		return err
	}

	target, err := w.determineReleaseTarget(ctx)
	if err != nil {
		return err
	}

	switch w.config.Phase {
	case PhaseBuild:
		if err := w.prepareOutputDir(); err != nil {
			return err
		}
		return w.stageArtifacts(ctx, target)
	case PhasePublish:
		if err := w.finishArtifacts(ctx, target); err != nil {
			return err
		}
	case PhaseAll:
		if err := w.prepareOutputDir(); err != nil {
			return err
		}
		if err := w.buildArtifacts(ctx); err != nil {
			return err
		}
	default:
		return fmt.Errorf("%w: %s", errWorkflowPhaseInvalid, w.config.Phase)
	}

	return w.publish(ctx, target)
}

// validateRelease checks the version, tag, branch and changelog. Each phase checks them, so that the publish phase
// does not publish a release that became invalid while the files were being signed.
func (w *Workflow) validateRelease(ctx context.Context) error {
	if err := w.parseTag(); err != nil {
		return err
	}
	if err := w.validateTagNotExists(ctx); err != nil {
		return err
	}
	if err := w.enforceRefPolicy(ctx); err != nil {
		return err
	}
	return w.handleChangelog(ctx)
}

func (w *Workflow) publish(ctx context.Context, target string) error {
	if w.tag.Version.IsPrerelease {
		w.log.Step("Rechecking prerelease line before publication")
		if err := w.ensurePrereleaseLineOpen(ctx); err != nil {
			return err
		}
	}

	if err := w.createGitHubRelease(ctx, target); err != nil {
		return err
	}

	w.printSummary()
	return nil
}

func (w *Workflow) parseTag() error {
	w.log.Step("Validating version format")

	verStr := w.config.Version
	if !strings.HasPrefix(verStr, "v") {
		verStr = "v" + verStr
	}

	ver, err := version.Parse(verStr)
	if err != nil {
		return fmt.Errorf("parse version: %w", err)
	}

	w.tag = NewTag(w.component, ver)
	w.log.Detail("Tag", w.tag.Full())
	w.log.Detail("Version", ver.String())
	w.log.Detail("Release branch", w.tag.ReleaseBranch())
	w.log.Detail("Prerelease", strconv.FormatBool(ver.IsPrerelease))

	return nil
}

func (w *Workflow) validateTagNotExists(ctx context.Context) error {
	w.log.Step("Checking tag does not exist")

	tagFull := w.tag.Full()
	exists, err := w.git.TagExists(ctx, w.topology.SourceRemote, tagFull)
	if err != nil {
		return fmt.Errorf("check tag exists: %w", err)
	}

	if exists {
		if w.config.DryRun {
			w.log.Info("(dry-run) Tag %s already exists; continuing to validate build and release packaging", tagFull)
			return nil
		}
		w.log.Error("Tag %s already exists. Create a new patch version instead.", tagFull)
		return fmt.Errorf("%w: %s", ErrTagExists, tagFull)
	}

	w.log.Success("Tag does not exist")
	return nil
}

// enforceRefPolicy validates the current ref against release type rules.
func (w *Workflow) enforceRefPolicy(ctx context.Context) error {
	w.log.Step("Enforcing ref policy")

	currentBranch, err := w.git.CurrentBranch(ctx)
	if err != nil {
		return fmt.Errorf("get current branch: %w", err)
	}
	w.log.Detail("Current branch", currentBranch)

	if w.tag.Version.IsPrerelease {
		return w.enforcePrereleasePolicy(ctx, currentBranch)
	}

	return w.enforceStablePolicy(ctx, currentBranch)
}

func (w *Workflow) enforcePrereleasePolicy(ctx context.Context, currentBranch string) error {
	if currentBranch != mainBranch {
		if w.config.UnsafeSkipBranchCheck {
			w.log.Info("(unsafe-skip-branch-check) Ignoring branch requirement, on %s", currentBranch)
		} else {
			w.log.Error("Prerelease versions must be triggered from main branch")
			return fmt.Errorf("%w: got %s", ErrNotOnMain, currentBranch)
		}
	} else {
		w.log.Success("Prerelease release from main branch")
	}

	return w.ensurePrereleaseLineOpen(ctx)
}

func (w *Workflow) ensurePrereleaseLineOpen(ctx context.Context) error {
	releaseBranch := w.tag.ReleaseBranch()
	exists, err := w.git.RemoteBranchExists(ctx, w.topology.SourceRemote, releaseBranch)
	if err != nil {
		return fmt.Errorf("check release branch: %w", err)
	}
	if exists {
		w.log.Error(
			"Prerelease line for %s is closed by canonical branch %s",
			w.tag.Version.String(),
			releaseBranch,
		)
		return fmt.Errorf("%w: %s", errPrereleaseLineClosed, releaseBranch)
	}

	w.log.Success("Prerelease line is open")
	return nil
}

func (w *Workflow) validateWorkingTreeClean(ctx context.Context) error {
	return ensureWorkingTreeClean(ctx, w.git, w.log)
}

func (w *Workflow) prepareOutputDir() error {
	w.log.Step("Preparing output directory")
	if err := EnsureCleanDir(w.config.OutputDir); err != nil {
		return fmt.Errorf("clean output dir: %w", err)
	}
	w.log.Success("Output directory is ready")
	return nil
}

func (w *Workflow) enforceStablePolicy(ctx context.Context, currentBranch string) error {
	releaseBranch := w.tag.ReleaseBranch()
	branchExists, err := w.git.RemoteBranchExists(ctx, w.topology.SourceRemote, releaseBranch)
	if err != nil {
		return fmt.Errorf("check release branch: %w", err)
	}

	if !branchExists {
		w.log.Error("Release branch %s does not exist for stable release %s", releaseBranch, w.tag.Version.String())
		return fmt.Errorf("%w: %s", ErrReleaseBranchMissing, releaseBranch)
	}

	w.log.Detail("Release branch exists", releaseBranch)

	if currentBranch == releaseBranch {
		w.log.Success("Using release branch")
		return nil
	}

	if w.config.UnsafeSkipBranchCheck {
		w.log.Info("(unsafe-skip-branch-check) Ignoring branch requirement, on %s", currentBranch)
		return nil
	}

	if err := w.validateWorkingTreeClean(ctx); err != nil {
		return err
	}

	w.log.Info("Checking out release branch")
	if err := w.git.Checkout(ctx, releaseBranch); err != nil {
		return fmt.Errorf("checkout release branch: %w", err)
	}
	if err := w.git.Pull(ctx, w.topology.SourceRemote, releaseBranch); err != nil {
		return fmt.Errorf("pull release branch: %w", err)
	}

	w.log.Success("Using release branch")
	return nil
}

// handleChangelog validates that the changelog contains a section for the release version.
// Changelog promotion must be done via PR before triggering the release workflow.
func (w *Workflow) handleChangelog(_ context.Context) error {
	w.log.Step("Validating changelog")

	changelogFile := w.config.ChangelogPath
	if !filepath.IsAbs(changelogFile) {
		changelogFile = filepath.Join(w.config.RepoRoot, changelogFile)
	}
	//nolint:gosec // G304: changelog path is from config, not user input.
	content, err := os.ReadFile(changelogFile)
	if err != nil {
		return fmt.Errorf("read changelog: %w", err)
	}

	verStr := w.tag.Version.String()
	cl, err := changelog.Parse(string(content))
	if err != nil {
		return fmt.Errorf("parse changelog: %w", err)
	}

	if !cl.HasVersion(verStr) {
		w.log.Error("Changelog section [%s] not found", verStr)
		w.log.Error("Create a PR to promote [Unreleased] before releasing:")
		w.log.Error("  make release-prepare COMPONENT=%s VERSION=%s", w.component.Name, verStr)
		return fmt.Errorf("%w: %s", ErrChangelogMissing, verStr)
	}

	w.changelogContent = string(content)
	w.parsedChangelog = cl
	w.log.Success("Changelog section found")
	return nil
}

const stagedReleaseFile = ".staged-release"

// The two phases can run in separate checkouts. Match both the component tag and the exact revision.
func (w *Workflow) stagedRelease(target string) string {
	return w.tag.Full() + " " + target + "\n"
}

func (w *Workflow) stageArtifacts(ctx context.Context, target string) error {
	w.log.Step("Staging release artifacts for signing")

	if err := w.withSigningBuilder(func(builder SigningBuilder) error {
		if stageErr := builder.Stage(ctx, w.tag.Version, w.config.OutputDir, w.config.ToSignDir); stageErr != nil {
			return fmt.Errorf("stage: %w", stageErr)
		}
		return nil
	}); err != nil {
		return err
	}

	path := filepath.Join(w.config.OutputDir, stagedReleaseFile)
	if err := os.WriteFile(path, []byte(w.stagedRelease(target)), perm.FilePermDefault); err != nil {
		return fmt.Errorf("record staged release: %w", err)
	}
	w.log.Success("Staged release artifacts")
	w.log.Detail("Files to sign", w.config.ToSignDir)
	return nil
}

func (w *Workflow) finishArtifacts(ctx context.Context, target string) error {
	w.log.Step("Finishing release artifacts with signed files")

	path := filepath.Join(w.config.OutputDir, stagedReleaseFile)
	identity, readErr := fs.ReadFile(os.DirFS(w.config.OutputDir), stagedReleaseFile)
	if readErr != nil {
		return fmt.Errorf("read staged release: %w", readErr)
	}
	if string(identity) != w.stagedRelease(target) {
		return fmt.Errorf("%w: expected %s at %s", errStagedReleaseMismatch, w.tag.Full(), target)
	}
	// Finish computes checksums over the output directory. Keep staging metadata out of the release.
	if removeErr := os.Remove(path); removeErr != nil {
		return fmt.Errorf("remove staged release metadata: %w", removeErr)
	}

	var artifacts []string
	if err := w.withSigningBuilder(func(builder SigningBuilder) error {
		var finishErr error
		artifacts, finishErr = builder.Finish(ctx, w.tag.Version, w.config.OutputDir, w.config.SignedDir)
		if finishErr != nil {
			return fmt.Errorf("finish: %w", finishErr)
		}
		return nil
	}); err != nil {
		if restoreErr := os.WriteFile(path, identity, perm.FilePermDefault); restoreErr != nil {
			return errors.Join(err, fmt.Errorf("restore staged release metadata: %w", restoreErr))
		}
		return err
	}

	w.log.Success(fmt.Sprintf("Finished %d artifacts successfully", len(artifacts)))
	w.artifacts = append([]string(nil), artifacts...)
	return nil
}

func (w *Workflow) withSigningBuilder(use func(SigningBuilder) error) error {
	builder := w.builder
	if builder == nil {
		builder = w.component.Builder
	}
	signing, ok := builder.(SigningBuilder)
	if !ok {
		return fmt.Errorf("%w: %s", errBuilderCannotSign, w.component.Name)
	}
	return use(signing)
}

func (w *Workflow) buildArtifacts(ctx context.Context) error {
	w.log.Step("Building release artifacts")

	builder := w.builder
	if builder == nil {
		builder = w.component.Builder
	}

	if builder == nil {
		w.log.Info("Component has no builder - creating changelog-only release")
		return nil
	}

	w.log.Info("Building release artifacts...")
	artifacts, err := builder.Build(ctx, w.tag.Version, w.config.OutputDir)
	if err != nil {
		return fmt.Errorf("build: %w", err)
	}

	w.log.Success(fmt.Sprintf("Built %d artifacts successfully", len(artifacts)))
	w.artifacts = append([]string(nil), artifacts...)
	return nil
}

// createGitHubRelease creates the GitHub release. The gh CLI will automatically
// create the tag at the target branch if it doesn't exist.
func (w *Workflow) createGitHubRelease(ctx context.Context, target string) error {
	w.log.Step("Creating GitHub release")

	verStr := w.tag.Version.String()

	w.log.Info("Extracting release notes...")
	notes, err := w.parsedChangelog.ExtractNotes(verStr)
	if err != nil {
		return fmt.Errorf("extract release notes: %w", err)
	}
	notes, err = w.withComponentReleaseNotesIntro(notes)
	if err != nil {
		return fmt.Errorf("read release notes intro: %w", err)
	}
	if w.config.Draft {
		previousVersion := previousReleasedVersion(w.parsedChangelog, verStr)
		previousTag := ""
		if previousVersion != "" {
			previousTag = w.component.Tag(previousVersion)
		}
		notes = withFullChangelogLink(notes, previousTag, w.component.Tag(verStr))
	}
	w.log.Info("Release notes:")
	for line := range strings.SplitSeq(notes, "\n") {
		w.log.Info("  %s", line)
	}

	if dirErr := EnsureDir(w.config.OutputDir); dirErr != nil {
		return fmt.Errorf("ensure output dir: %w", dirErr)
	}

	notesFile := filepath.Join(w.config.OutputDir, releaseNotesFile)
	if writeErr := os.WriteFile(notesFile, []byte(notes), perm.FilePermDefault); writeErr != nil {
		return fmt.Errorf("write release notes: %w", writeErr)
	}

	assets := append([]string(nil), w.artifacts...)

	tagFull := w.tag.Full()
	title := w.component.ReleaseTitle(verStr)

	w.log.Info("Creating release with %d assets...", len(assets))
	w.log.Detail("Target commit", target)

	if w.config.DryRun {
		w.log.Info("(dry-run) Would create release:")
		w.log.Detail("Tag", tagFull)
		w.log.Detail("Title", title)
		w.log.Detail("Draft", strconv.FormatBool(w.config.Draft))
		w.log.Detail("Prerelease", strconv.FormatBool(w.tag.Version.IsPrerelease))
		for _, asset := range assets {
			w.log.Info("  Asset: %s", filepath.Base(asset))
		}
		return nil
	}

	opts := Options{
		Tag:             tagFull,
		Title:           title,
		NotesFile:       notesFile,
		Target:          target,
		Repository:      w.topology.BaseRepository.NameWithOwner,
		Assets:          assets,
		Draft:           w.config.Draft,
		Prerelease:      w.tag.Version.IsPrerelease,
		FailOnNoCommits: true,
	}

	// gh CLI needs to run from repo root
	w.gh.SetWorkdir(w.config.RepoRoot)

	if err := w.gh.CreateRelease(ctx, opts); err != nil {
		return fmt.Errorf("create release: %w", err)
	}

	w.log.Success("GitHub release created")
	return nil
}

func (w *Workflow) determineReleaseTarget(ctx context.Context) (string, error) {
	target, err := w.git.HeadCommit(ctx)
	if err != nil {
		return "", fmt.Errorf("resolve release target commit: %w", err)
	}
	target = strings.TrimSpace(target)
	if target == "" {
		return "", errReleaseTargetMissing
	}
	return target, nil
}

func (w *Workflow) printSummary() {
	w.log.Step("Release Summary")
	w.log.Detail("Component", w.component.Name)
	w.log.Detail("Tag", w.tag.Full())
	w.log.Detail("Version", w.tag.Version.String())
	w.log.Detail("Prerelease", strconv.FormatBool(w.tag.Version.IsPrerelease))
	w.log.Detail("Draft", strconv.FormatBool(w.config.Draft))
	w.log.Detail("Dry run", strconv.FormatBool(w.config.DryRun))

	if w.config.DryRun {
		w.log.Info("")
		w.log.Info("Dry run completed - no changes were made")
	} else {
		w.log.Info("")
		w.log.Success("Release workflow completed successfully!")
	}
}

const releaseNotesIntroFile = "RELEASE_NOTES_INTRO.md"

func (w *Workflow) withComponentReleaseNotesIntro(notes string) (string, error) {
	introPath, err := w.componentReleaseNotesIntroPath()
	if err != nil {
		return "", err
	}
	intro, err := fs.ReadFile(os.DirFS(w.config.RepoRoot), introPath)
	if err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return strings.TrimSpace(notes), nil
		}
		return "", fmt.Errorf("read %s: %w", introPath, err)
	}
	return withReleaseNotesIntro(notes, string(intro)), nil
}

func (w *Workflow) componentReleaseNotesIntroPath() (string, error) {
	introPath := filepath.Join(w.config.RepoRoot, w.component.SourcePath, releaseNotesIntroFile)
	rel, err := filepath.Rel(w.config.RepoRoot, introPath)
	if err != nil {
		return "", fmt.Errorf("evaluate release notes intro path: %w", err)
	}
	if rel == "." || rel == ".." || strings.HasPrefix(rel, ".."+string(filepath.Separator)) {
		return "", fmt.Errorf("%w: %s", errUnsafeReleaseNotesPath, introPath)
	}
	rel = filepath.ToSlash(rel)
	if !fs.ValidPath(rel) {
		return "", fmt.Errorf("%w: %s", errUnsafeReleaseNotesPath, introPath)
	}
	return rel, nil
}

func withReleaseNotesIntro(notes, intro string) string {
	intro = strings.TrimSpace(intro)
	notes = strings.TrimSpace(notes)
	if intro == "" {
		return notes
	}
	if notes == "" {
		return intro
	}
	return intro + "\n\n## Changelog\n\n" + notes
}
