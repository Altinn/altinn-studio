// Package main provides a standalone release tooling CLI.
//
//nolint:forbidigo // CLI tool uses fmt.Print for output
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"os"

	"altinn.studio/releaser/internal"
)

var (
	errComponentRequired         = errors.New("component is required")
	errBaseBranchRequired        = errors.New("base-branch is required")
	errReleaseVersionRequired    = errors.New("version or release kind is required")
	errReleaseCommitLineRequired = errors.New("commit and line are required")
	errBaseHeadRequired          = errors.New("base and head are required")
	errAppVersionRequired        = errors.New("version is required")
	errWorkflowRequiresCI        = errors.New(
		"workflow command may only run in CI; use -dry-run for local validation",
	)
)

func main() {
	if len(os.Args) < 2 {
		printUsage()
		os.Exit(1)
	}

	var err error
	switch os.Args[1] {
	case "workflow":
		err = runWorkflow(os.Args[2:])
	case "prepare":
		err = runPrepare(os.Args[2:])
	case "backport":
		err = runBackport(os.Args[2:])
	case "validate-changelog":
		err = runValidateChangelog(os.Args[2:])
	case "validate-changelogs":
		err = runValidateChangelogs(os.Args[2:])
	case "resolve-version":
		err = runResolveVersion(os.Args[2:])
	case "update-app-template":
		err = runUpdateAppTemplate(os.Args[2:])
	case "help", "-h", "--help":
		printUsage()
		return
	default:
		fmt.Fprintf(os.Stderr, "unknown command: %s\n\n", os.Args[1])
		printUsage()
		os.Exit(1)
	}

	if err != nil {
		fmt.Fprintf(os.Stderr, "error: %v\n", err)
		os.Exit(1)
	}
}

func printUsage() {
	fmt.Print(`releaser - Release tooling for Altinn Studio components

Usage: releaser <command> [options]

Commands:
  workflow            Run the complete release workflow (for CI)
  prepare             Create a changelog promotion PR for release
  backport            Cherry-pick a commit to a release branch with changelog handling
  validate-changelog  Validate a component changelog was modified and release-ready
  validate-changelogs Validate the structure and entry length of every changed CHANGELOG.md
  resolve-version     Print the release version resolved from a component changelog
  update-app-template Move the app template of a release's major version to that release

Notes:
  - workflow resolves the release version from CHANGELOG.md using -base-branch
  - non-dry-run workflow is CI-only (requires CI=true)

Run 'releaser <command> -h' for command-specific help.
`)
}

func runWorkflow(args []string) error {
	fs := flag.NewFlagSet("workflow", flag.ExitOnError)
	component := fs.String("component", "", "Component name (e.g., studioctl)")
	baseBranch := fs.String("base-branch", "", "Base branch (main or release/<component>/vX.Y)")
	dryRun := fs.Bool("dry-run", false, "Validate without creating tags/releases")
	skipBranchCheck := fs.Bool("skip-branch-check", false, "Skip branch requirement (unsafe)")
	phaseName := fs.String("phase", "all", "Part of the workflow to run: all, build, or publish")
	toSignDir := fs.String("to-sign", "", "Build phase: directory to copy the files to sign to")
	signedDir := fs.String("signed", "", "Publish phase: directory with the signed files")
	fs.Usage = func() {
		fmt.Print(`Usage: releaser workflow [options]

Runs the complete release workflow. Version is derived from changelog:
  - base-branch=main -> latest prerelease version
  - base-branch=release/<component>/vX.Y -> latest stable on that line

Then it:
  1. Enforces ref policy (prerelease from main, stable from release branch)
  2. Validates changelog has version section (use 'prepare' first)
  3. Builds release artifacts (if component has a builder)
  4. Creates GitHub release (tag created automatically)

To sign files in a separate job, run it in two phases. Both validate the release.
  - build stages the artifacts and copies the files to sign to -to-sign
  - publish finishes the staged artifacts with the files in -signed and
    creates the release

Options:
`)
		fs.PrintDefaults()
		fmt.Print(`
Examples:
  releaser workflow -component studioctl -base-branch main
  releaser workflow -component studioctl -base-branch release/studioctl/v1.2
  releaser workflow -component studioctl -base-branch main -phase build -to-sign ../../../build/to-sign
`)
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}
	if *component == "" {
		fs.Usage()
		return errComponentRequired
	}
	if *baseBranch == "" {
		fs.Usage()
		return errBaseBranchRequired
	}
	phase, err := internal.ParseWorkflowPhase(*phaseName)
	if err != nil {
		return fmt.Errorf("parse phase: %w", err)
	}

	if err := validateWorkflowExecutionContext(*dryRun); err != nil {
		return fmt.Errorf("validate workflow execution context: %w", err)
	}
	if err := registerBuilders(); err != nil {
		return fmt.Errorf("register builders: %w", err)
	}

	req := internal.WorkflowRequest{
		Component:             *component,
		BaseBranch:            *baseBranch,
		Phase:                 phase,
		ToSignDir:             *toSignDir,
		SignedDir:             *signedDir,
		DryRun:                *dryRun,
		Draft:                 true,
		UnsafeSkipBranchCheck: *skipBranchCheck,
	}
	if err := internal.RunWorkflow(context.Background(), req, internal.NewConsoleLogger()); err != nil {
		return fmt.Errorf("workflow: %w", err)
	}
	return nil
}

func runResolveVersion(args []string) error {
	fs := flag.NewFlagSet("resolve-version", flag.ExitOnError)
	component := fs.String("component", "", "Component name (e.g., studioctl)")
	baseBranch := fs.String("base-branch", "", "Base branch (main or release/<component>/vX.Y)")
	fs.Usage = func() {
		fmt.Print(`Usage: releaser resolve-version -component <name> -base-branch <branch>

Prints the release version resolved from the component changelog.

Version behavior:
  - base-branch=main -> latest prerelease version
  - base-branch=release/<component>/vX.Y -> latest stable on that line

Options:
`)
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}
	if *component == "" {
		fs.Usage()
		return errComponentRequired
	}
	if *baseBranch == "" {
		fs.Usage()
		return errBaseBranchRequired
	}

	git := internal.NewGitCLI()
	root, err := git.RepoRoot(context.Background())
	if err != nil {
		return fmt.Errorf("get repo root: %w", err)
	}

	version, err := internal.ResolveWorkflowVersion(*component, *baseBranch, root)
	if err != nil {
		return fmt.Errorf("resolve version: %w", err)
	}
	fmt.Println(version)
	return nil
}

func runPrepare(args []string) error {
	fs := flag.NewFlagSet("prepare", flag.ExitOnError)
	component := fs.String("component", "", "Component name (required, e.g., studioctl)")
	version := fs.String("version", "", "Explicit version to release (e.g., v1.2.3)")
	kind := fs.String("kind", "", "Release kind when version is omitted: prerelease, stabilization, or patch")
	line := fs.String("line", "", "Release line for a planned prerelease or patch release (e.g., v1.0)")
	dryRun := fs.Bool("dry-run", false, "Show what would be done without making changes")
	yes := fs.Bool("yes", false, "Skip confirmation prompts")
	yesShort := fs.Bool("y", false, "Alias for -yes")
	open := fs.Bool("open", false, "Open created PR in browser")
	fs.Usage = func() {
		fmt.Print(`Usage: releaser prepare -component <name> (-kind <kind> | -version <version>) [options]

Creates a PR to promote [Unreleased] changelog entries to the next inferred or specified version.
After merging the PR, CI can run the release workflow if configured.

Version behavior:
  - Release state is read from the canonical GitHub repository behind the configured fork
  - -kind prerelease: increments the active prerelease sequence from main
  - -kind prerelease -line vX.Y: starts a newer line at the current channel's first sequence
  - -kind stabilization: removes the active prerelease suffix from main
  - -kind patch -line vX.Y: resolves vX.Y.Z+1 from release/<component>/vX.Y
  - -version vX.Y.Z: uses the explicit version and existing branch policy

Steps performed:
  1. Creates branch 'release-prep/<component>-<version>'
  2. Promotes [Unreleased] to [<version>] in CHANGELOG.md
  3. Prompts before commit/push/PR actions (unless -y/-yes)
  4. Commits the change
  5. Pushes the branch
  6. Creates PR with 'release/<component>' label

Options:
`)
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}
	if *component == "" {
		fs.Usage()
		return errComponentRequired
	}
	if *version == "" && *kind == "" {
		fs.Usage()
		return errReleaseVersionRequired
	}

	assumeYes := *yes || *yesShort
	var prompter internal.ConfirmationPrompter
	if shouldPromptPrepare(*dryRun, assumeYes, isInteractiveInput(os.Stdin)) {
		prompter = internal.NewConsolePrompter()
	}

	req := internal.PrepareRequest{
		Component:     *component,
		Version:       *version,
		Kind:          *kind,
		Line:          *line,
		ChangelogPath: "",
		Open:          *open,
		DryRun:        *dryRun,
		Prompter:      prompter,
	}
	if err := internal.RunPrepare(context.Background(), req, internal.NewConsoleLogger()); err != nil {
		return fmt.Errorf("prepare: %w", err)
	}
	return nil
}

func runBackport(args []string) error {
	fs := flag.NewFlagSet("backport", flag.ExitOnError)
	component := fs.String("component", "", "Component name (required, e.g., studioctl)")
	commit := fs.String("commit", "", "Commit SHA to backport (required)")
	line := fs.String("line", "", "Release line to backport to (required, e.g., v1.0)")
	dryRun := fs.Bool("dry-run", false, "Show what would be done without making changes")
	yes := fs.Bool("yes", false, "Skip confirmation prompts")
	yesShort := fs.Bool("y", false, "Alias for -yes")
	open := fs.Bool("open", false, "Open created PR in browser")
	fs.Usage = func() {
		fmt.Print(`Usage: releaser backport -component <name> -commit <sha> -line <version> [options]

Cherry-picks a commit from main to a backport branch, handling changelog entries properly.

Steps performed:
  1. Extracts changelog entries from the commit's diff
  2. Prompts if current branch is not main (unless -y/-yes)
  3. Fetches and checks out the release branch
  4. Creates a backport branch
  5. Cherry-picks the commit without auto-committing
  6. Restores the release branch's CHANGELOG.md (undoes cherry-picked changelog)
  7. Inserts extracted entries into [Unreleased] section
  8. Creates commit referencing original SHA
  9. Pushes the backport branch
 10. Creates a PR targeting the release branch (label: backport)

After merging the backport PR, use 'releaser prepare -component <name> -kind patch -line vX.Y'
to create the release PR (then CI can run the release workflow if configured).

Options:
`)
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}
	if *component == "" {
		fs.Usage()
		return errComponentRequired
	}
	if *commit == "" || *line == "" {
		fs.Usage()
		return errReleaseCommitLineRequired
	}

	assumeYes := *yes || *yesShort
	var prompter internal.ConfirmationPrompter
	if shouldPromptPrepare(*dryRun, assumeYes, isInteractiveInput(os.Stdin)) {
		prompter = internal.NewConsolePrompter()
	}

	req := internal.BackportRequest{
		Component:     *component,
		Commit:        *commit,
		Line:          *line,
		ChangelogPath: "",
		Open:          *open,
		DryRun:        *dryRun,
		Prompter:      prompter,
	}
	if err := internal.RunBackport(context.Background(), req, internal.NewConsoleLogger()); err != nil {
		return fmt.Errorf("backport: %w", err)
	}
	return nil
}

func runValidateChangelog(args []string) error {
	fs := flag.NewFlagSet("validate-changelog", flag.ExitOnError)
	component := fs.String("component", "", "Component name (required, e.g., studioctl)")
	base := fs.String("base", "", "Base commit SHA (required)")
	head := fs.String("head", "", "Head commit SHA (required)")
	fs.Usage = func() {
		fmt.Print(`Usage: releaser validate-changelog -component <name> -base <sha> -head <sha>

Validates that the changelog was modified and has content in the [Unreleased] section.
Used in CI to enforce changelog updates in PRs.

Checks performed:
  1. Verifies changelog file was modified between base and head
  2. Validates [Unreleased] has at least one category and entry OR this is a release-promotion PR
  3. Validates released sections (if present) have no duplicates and are semver-descending

Options:
`)
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}
	if *component == "" {
		fs.Usage()
		return errComponentRequired
	}
	if *base == "" || *head == "" {
		fs.Usage()
		return errBaseHeadRequired
	}

	req := internal.ValidationRequest{
		Component:     *component,
		Base:          *base,
		Head:          *head,
		ChangelogPath: "",
	}
	if err := internal.RunValidation(context.Background(), req, internal.NewConsoleLogger()); err != nil {
		return fmt.Errorf("validate changelog: %w", err)
	}

	fmt.Println("changelog validated")
	return nil
}

func runValidateChangelogs(args []string) error {
	fs := flag.NewFlagSet("validate-changelogs", flag.ExitOnError)
	base := fs.String("base", "", "Base commit SHA (optional; validates all tracked changelogs if omitted)")
	head := fs.String("head", "", "Head commit SHA (optional; validates all tracked changelogs if omitted)")
	fs.Usage = func() {
		fmt.Print(`Usage: releaser validate-changelogs [-base <sha> -head <sha>]

Validates the Keep a Changelog structure of every changed CHANGELOG.md in the
repository, regardless of component. Component-agnostic: any project's changelog
is covered automatically with no registry or workflow wiring.

When -base and -head are given, only changelogs changed in that range are
validated. Otherwise every tracked CHANGELOG.md is validated. Vendored and
generated changelogs (node_modules, .nuget, _testapps, etc.) are skipped.

Structural errors fail (category order, invalid categories, version ordering,
duplicate versions). With a range, so do [Unreleased] entries longer than 60
words that are new or changed since -head diverged from -base; links are not
counted. Release-policy semantics are not enforced here; use
'validate-changelog' for a specific component's release readiness.

Options:
`)
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}

	if err := internal.RunStructureValidation(
		context.Background(),
		*base,
		*head,
		internal.NewConsoleLogger(),
	); err != nil {
		return fmt.Errorf("validate changelogs: %w", err)
	}

	fmt.Println("changelogs validated")
	return nil
}

func shouldPromptPrepare(dryRun, assumeYes, interactive bool) bool {
	return !dryRun && !assumeYes && interactive
}

func isInteractiveInput(in *os.File) bool {
	if in == nil {
		return false
	}
	info, err := in.Stat()
	if err != nil {
		return false
	}
	return info.Mode()&os.ModeCharDevice != 0
}

func validateWorkflowExecutionContext(dryRun bool) error {
	if dryRun {
		return nil
	}
	if isCIEnvironment() {
		return nil
	}
	return errWorkflowRequiresCI
}

func isCIEnvironment() bool {
	return os.Getenv("CI") == "true"
}

func runUpdateAppTemplate(args []string) error {
	fs := flag.NewFlagSet("update-app-template", flag.ExitOnError)
	release := fs.String("version", "", "Released app version (e.g., 9.0.0-preview.19)")
	fs.Usage = func() {
		fmt.Print(`Usage: releaser update-app-template -version <version>

Moves src/App/template/v<major>/src to an app release: the Altinn.App package
references in App/App.csproj and the app-dist schema URLs in its JSON files.
Leaves the template as it is when the release is not newer than the template,
or is a prerelease while the template is on a stable release.

Options:
`)
		fs.PrintDefaults()
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}
	if *release == "" {
		fs.Usage()
		return errAppVersionRequired
	}

	root, err := internal.NewGitCLI().RepoRoot(context.Background())
	if err != nil {
		return fmt.Errorf("get repo root: %w", err)
	}

	update, err := internal.UpdateAppTemplate(root, *release)
	if err != nil {
		return fmt.Errorf("update app template: %w", err)
	}
	if update.Changed {
		fmt.Printf("Moved %s from %s to %s\n", update.TemplateDir, update.From, update.To)
		return nil
	}
	fmt.Printf("Left %s as it is: %s\n", update.TemplateDir, update.Reason)
	return nil
}
