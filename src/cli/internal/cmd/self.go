package cmd

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	iofs "io/fs"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"

	envtypes "altinn.studio/studioctl/internal/cmd/env"
	envregistry "altinn.studio/studioctl/internal/cmd/env/registry"
	selfcmd "altinn.studio/studioctl/internal/cmd/self"
	"altinn.studio/studioctl/internal/config"
	installpkg "altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/migrations"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

const (
	selfCompleteInstallSubcmd = "__complete-install"
	selfMigrateSubcmd         = "__migrate"
	selfWindowsHelperSubcmd   = "__windows-helper"
	selfUpdateSubcmd          = "update"
	selfUpgradeSubcmd         = "upgrade"
	selfUninstallSubcmd       = "uninstall"
)

// SelfCommand implements the 'self' subcommand.
type SelfCommand struct {
	cfg              *config.Config
	out              *ui.Output
	service          *installpkg.Service
	transition       *selfcmd.Transition
	interactiveInput func() (io.Reader, func() error, error)
	addToUserPath    func(dir string, out *ui.Output) (bool, error)
}

type applyBundleOptions struct {
	TargetDir  string
	Candidates []selfcmd.Candidate
	WarnPath   bool
	// AddToPath lets a Windows install add TargetDir to the user's PATH. It is false when --path chose TargetDir.
	AddToPath bool
}

type uninstallBinaryFunc func() (installpkg.UninstallResult, error)

// NewSelfCommand creates a new self command.
func NewSelfCommand(cfg *config.Config, out *ui.Output) *SelfCommand {
	return &SelfCommand{
		cfg:              cfg,
		out:              out,
		service:          installpkg.NewService(cfg, envInstallHooks(cfg, out)),
		transition:       selfcmd.NewTransition(cfg, out),
		interactiveInput: ui.InteractiveInput,
		addToUserPath:    selfcmd.AddToUserPath,
	}
}

func envInstallHooks(cfg *config.Config, out *ui.Output) func(context.Context) error {
	return func(ctx context.Context) error {
		envs, err := envregistry.Envs(
			envregistry.WithConfig(cfg),
			envregistry.WithOutput(out),
		)
		if err != nil {
			return fmt.Errorf("load environments: %w", err)
		}
		return runEnvInstallHooks(ctx, envs)
	}
}

func runEnvInstallHooks(ctx context.Context, envs []envtypes.Env) error {
	for _, env := range envs {
		installer, ok := env.(envtypes.Installer)
		if !ok {
			continue
		}
		if err := installer.OnInstall(ctx); err != nil {
			return fmt.Errorf("%s install hook: %w", env.Name(), err)
		}
	}
	return nil
}

// Name returns the command name.
func (c *SelfCommand) Name() string { return "self" }

// Synopsis returns a short description.
func (c *SelfCommand) Synopsis() string { return fmt.Sprintf("Manage %s itself", osutil.CurrentBin()) }

// Usage returns the full help text.
func (c *SelfCommand) Usage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s self <subcommand> [options]", osutil.CurrentBin()),
		"",
		fmt.Sprintf("Manage the %s installation.", osutil.CurrentBin()),
		"",
		"Subcommands:",
		"  install   Install binary, studioctl-server, and localtest resources",
		"  update    Check for and install updates (alias: upgrade)",
		"  uninstall Remove installed binary",
		"",
		fmt.Sprintf("Run '%s self <subcommand> --help' for more information.", osutil.CurrentBin()),
	)
}

// Run executes the command.
func (c *SelfCommand) Run(ctx context.Context, args []string) error {
	if len(args) == 0 {
		c.out.Print(c.Usage())
		return nil
	}

	subCmd := args[0]
	subArgs := args[1:]

	switch subCmd {
	case "install":
		return c.runInstall(ctx, subArgs)
	case selfUpdateSubcmd, selfUpgradeSubcmd:
		return c.runUpdate(ctx, subCmd, subArgs)
	case selfUninstallSubcmd:
		return c.runUninstall(ctx, subArgs)
	case selfCompleteInstallSubcmd, selfMigrateSubcmd:
		// __migrate is a preview.7 compatibility alias used by old updaters after replacing the binary.
		return c.runCompleteInstall(ctx, subArgs)
	case selfWindowsHelperSubcmd:
		return c.runWindowsSelfHelper(ctx, subArgs)
	case "-h", flagHelp, helpSubcmd:
		c.out.Print(c.Usage())
		return nil
	default:
		return fmt.Errorf("%w: %s", ErrUnknownSubcommand, subCmd)
	}
}

func (c *SelfCommand) runInstall(ctx context.Context, args []string) error {
	fs := flag.NewFlagSet("self install", flag.ContinueOnError)
	fs.Usage = func() {
		c.out.Print(joinLines(
			fmt.Sprintf("Usage: %s self install [options]", osutil.CurrentBin()),
			"",
			fmt.Sprintf("Install %s, studioctl-server, and localtest resources.", osutil.CurrentBin()),
			"",
			"Options:",
			"  --path DIR          Install binary to specific directory (non-interactive)",
			"  --force             Stop the environment even while others use it",
			"  -h, --help          Show this help message",
			"",
			"If --path is not specified, an interactive picker will prompt you to",
			"choose from detected installation locations. If no terminal input is",
			"available, the recommended writable location is used automatically.",
		))
	}

	var targetPath string
	var force bool
	fs.StringVar(&targetPath, "path", "", "Install to specific directory")
	fs.BoolVar(&force, "force", false, "Stop the environment even while others use it")
	// TODO: Remove --skip-resources after releases that passed it from install scripts are no longer supported.
	fs.Bool("skip-resources", false, "Deprecated no-op compatibility flag")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return nil
		}
		return fmt.Errorf("parsing flags: %w", err)
	}

	candidates := selfcmd.DetectCandidates(nil)

	explicitPath := targetPath != ""
	if targetPath == "" {
		selected, err := c.resolveInstallLocation(ctx, candidates)
		if err != nil {
			return err
		}
		if selected == "" {
			return nil
		}
		targetPath = selected
	}

	// Only studioctl's own locations go on PATH. A directory reused because studioctl is on PATH there may be one an
	// earlier --path chose.
	addToPath := !explicitPath && selfcmd.IsCandidateLocation(targetPath, candidates)
	release, err := c.lockUnlessEnvInUse(ctx, "self install", force, false)
	if err != nil {
		return err
	}
	defer release()
	return c.performInstall(ctx, targetPath, candidates, addToPath)
}

func (c *SelfCommand) resolveInstallLocation(
	ctx context.Context,
	candidates []selfcmd.Candidate,
) (string, error) {
	if dir, ok := selfcmd.ExistingInstallDir(); ok {
		c.out.Verbosef("using existing install location: %s", dir)
		return dir, nil
	}

	input, cleanup, err := c.interactiveInput()
	if err != nil {
		c.out.Verbosef("terminal input unavailable, using default install location: %v", err)
		return c.defaultInstallLocation(candidates)
	}
	defer func() {
		if cleanupErr := cleanup(); cleanupErr != nil {
			c.out.Verbosef("failed to close terminal input: %v", cleanupErr)
		}
	}()

	return c.pickInstallLocation(ctx, input, candidates)
}

func (c *SelfCommand) defaultInstallLocation(candidates []selfcmd.Candidate) (string, error) {
	target, ok := selfcmd.DefaultInstallLocation(candidates)
	if ok {
		return target, nil
	}

	return "", c.handleNoWritableLocations()
}

func (c *SelfCommand) pickInstallLocation(
	ctx context.Context,
	input io.Reader,
	candidates []selfcmd.Candidate,
) (string, error) {
	if len(candidates) == 0 {
		return "", c.handleNoWritableLocations()
	}

	picker := selfcmd.NewPicker(c.out, input, candidates)
	selected, err := picker.Run(ctx)
	if err != nil {
		return "", fmt.Errorf("select install location: %w", err)
	}
	return selected, nil
}

func (c *SelfCommand) performInstall(
	ctx context.Context,
	targetPath string,
	candidates []selfcmd.Candidate,
	addToPath bool,
) error {
	bundle, err := c.service.CurrentBundle(os.Getenv(config.EnvResourcesArchive), targetPath)
	if err != nil {
		return fmt.Errorf("create install bundle: %w", err)
	}

	return c.applyBundle(ctx, bundle, applyBundleOptions{
		TargetDir:  targetPath,
		Candidates: candidates,
		WarnPath:   true,
		AddToPath:  addToPath,
	})
}

// shouldBaselineMigrations reports whether config initialization created a pristine home.
// Existing releases may predate migrations.json, but every completed install leaves files behind.
func shouldBaselineMigrations(home string) (bool, error) {
	root, err := filepath.EvalSymlinks(home)
	if err != nil {
		return false, fmt.Errorf("resolve studioctl home %q: %w", home, err)
	}
	hasState := false
	err = filepath.WalkDir(root, func(path string, entry iofs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if path == root || entry.IsDir() {
			return nil
		}
		hasState = true
		return iofs.SkipAll
	})
	if err != nil {
		return false, fmt.Errorf("inspect studioctl home %q: %w", home, err)
	}
	return !hasState, nil
}

func (c *SelfCommand) applyBundle(
	ctx context.Context,
	bundle installpkg.Bundle,
	opts applyBundleOptions,
) error {
	baselineMigrations, err := shouldBaselineMigrations(c.cfg.Home)
	if err != nil {
		return err
	}

	state, err := c.transition.Prepare(ctx)
	if err != nil {
		return fmt.Errorf("prepare self operation: %w", err)
	}
	installedPath := ""
	restoreOnFailure := true
	defer func() {
		if restoreOnFailure {
			c.transition.Restore(ctx, state, installedPath)
		}
	}()

	result, err := c.service.InstallBundleBinary(bundle, installpkg.BinaryInstallOptions{
		BeforeInstallBinary: func(path string) {
			c.out.Printlnf("Installing binary to %s...", path)
		},
		AfterInstallBinary: func(result installpkg.BundleInstallResult) {
			if result.BinaryAlreadyInstalled {
				c.out.Successf("%s is already installed at this location.", osutil.CurrentBin())
			} else {
				c.out.Successf("Binary installed to %s", result.BinaryPath)
			}

			if opts.WarnPath {
				c.addToPathOrExplain(opts)
			}
		},
	})
	installedPath = result.BinaryPath
	if err != nil {
		return fmt.Errorf("install binary: %w", err)
	}
	if err := c.runInstalledCompleteInstall(ctx, installedPath, baselineMigrations); err != nil {
		return fmt.Errorf("complete install: %w", err)
	}
	restoreOnFailure = false
	return nil
}

// addToPathOrExplain adds the install directory to the user's PATH on Windows. Elsewhere, or when that fails, it
// prints how to add it unless this process already has it on PATH.
func (c *SelfCommand) addToPathOrExplain(opts applyBundleOptions) {
	inPath := selfcmd.LocationInPath(opts.TargetDir, opts.Candidates)
	// This process's PATH can hold the directory for this session only, so check the user's saved PATH as well.
	if opts.AddToPath && runtime.GOOS == osutil.OSWindows {
		added, err := c.addToUserPath(opts.TargetDir, c.out)
		switch {
		case err != nil:
			c.out.Verbosef("failed to add %s to PATH: %v", opts.TargetDir, err)
		case added:
			c.out.Successf(
				"Added %s to your PATH. Terminals opened from now on will find %s.",
				opts.TargetDir,
				selfcmd.InstalledCommandName,
			)
			return
		case !inPath:
			c.out.Printlnf(
				"%s is already on your PATH. Terminals opened from now on will find %s.",
				opts.TargetDir,
				selfcmd.InstalledCommandName,
			)
			return
		default:
			return
		}
	}
	if inPath {
		return
	}

	c.out.Println("")
	c.out.Warning("This directory is not in your PATH.")
	c.out.Println("")
	c.out.Println(selfcmd.LocationPathInstructions(opts.TargetDir))
}

func (c *SelfCommand) handleNoWritableLocations() error {
	c.out.Error("No writable installation locations found.")
	c.out.Println("")
	c.out.Printlnf("You can manually install %s by copying it to a directory in your PATH.", osutil.CurrentBin())
	c.out.Println("Common locations include:")
	c.out.Println("  - ~/.local/bin (Linux/macOS)")
	c.out.Println("  - /usr/local/bin (requires sudo)")
	return selfcmd.ErrNoWritableInstallLocation
}

// runUpdate installs a newer release. The name is the subcommand the user typed, so help
// output matches the invocation whether they ran 'update' or its 'upgrade' alias.
func (c *SelfCommand) runUpdate(ctx context.Context, name string, args []string) error {
	fs := flag.NewFlagSet("self "+name, flag.ContinueOnError)
	fs.Usage = func() {
		c.out.Print(joinLines(
			fmt.Sprintf("Usage: %s self %s [options]", osutil.CurrentBin(), name),
			"",
			fmt.Sprintf("Update %s in-place.", osutil.CurrentBin()),
			"",
			"Options:",
			"  --version VERSION    Release version (vX.Y.Z or studioctl/vX.Y.Z, default: newest available)",
			"  --skip-checksum      Skip SHA256 checksum verification",
			"  --force              Stop the environment even while others use it",
			"  -h, --help           Show this help message",
		))
	}

	var version string
	var skipChecksum bool
	var force bool
	fs.StringVar(&version, "version", "", "Release version")
	fs.BoolVar(&skipChecksum, "skip-checksum", false, "Skip SHA256 checksum verification")
	fs.BoolVar(&force, "force", false, "Stop the environment even while others use it")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return nil
		}
		return fmt.Errorf("parsing flags: %w", err)
	}

	opts := installpkg.UpdateOptions{
		Version:      version,
		SkipChecksum: skipChecksum,
	}

	target, proceed, err := c.resolveUpdateTarget(ctx, opts)
	if err != nil {
		return err
	}
	if !proceed {
		return nil
	}

	// Pin the download to the resolved version so we do not resolve the latest
	// release a second time.
	opts.Version = target
	resolved, err := c.service.ResolveUpdateBundle(ctx, opts)
	if err != nil {
		return fmt.Errorf("resolve update bundle: %w", err)
	}
	return c.installUpdate(ctx, resolved, "self "+name, target, force)
}

// installUpdate installs the resolved update, unless others use the environment that it stops.
func (c *SelfCommand) installUpdate(
	ctx context.Context,
	resolved installpkg.ResolvedBundle,
	command string,
	target string,
	force bool,
) error {
	release, err := c.lockUnlessEnvInUse(ctx, command, force, false)
	if err != nil {
		if resolved.Cleanup != nil {
			err = errors.Join(err, resolved.Cleanup())
		}
		return err
	}
	defer release()
	if runtime.GOOS == osutil.OSWindows {
		if err := c.startWindowsUpdateHelper(ctx, resolved); err != nil {
			if resolved.Cleanup != nil {
				err = errors.Join(err, resolved.Cleanup())
			}
			return err
		}
		c.out.Successf(
			"%s update to %s started. The replacement will finish after this process exits.",
			osutil.CurrentBin(),
			target,
		)
		return nil
	}
	if resolved.Cleanup != nil {
		defer func() {
			if cleanupErr := resolved.Cleanup(); cleanupErr != nil {
				c.out.Verbosef("failed to clean up update bundle: %v", cleanupErr)
			}
		}()
	}

	if err := c.applyBundle(ctx, resolved.Bundle, applyBundleOptions{
		TargetDir:  "",
		Candidates: nil,
		WarnPath:   false,
		AddToPath:  false,
	}); err != nil {
		return fmt.Errorf("apply update bundle: %w", err)
	}

	c.out.Successf("%s updated successfully to %s.", osutil.CurrentBin(), target)
	return nil
}

// resolveUpdateTarget resolves and reports the release version an update would
// install. It returns proceed=false when the running build is already on the
// target version, in which case no update is needed.
func (c *SelfCommand) resolveUpdateTarget(
	ctx context.Context,
	opts installpkg.UpdateOptions,
) (target string, proceed bool, err error) {
	c.out.Printlnf("Current version: %s", c.cfg.Version)

	target, err = c.service.ResolveUpdateVersion(ctx, opts)
	if err != nil {
		return "", false, fmt.Errorf("resolve update version: %w", err)
	}

	versionLabel := "Latest version"
	if opts.Version != "" {
		versionLabel = "Target version"
	}
	c.out.Printlnf("%s: %s", versionLabel, target)

	if isSameReleaseVersion(c.cfg.Version.String(), target) {
		c.out.Successf("%s is already up to date.", osutil.CurrentBin())
		return target, false, nil
	}

	c.out.Printlnf("Updating to %s...", target)
	return target, true, nil
}

// isSameReleaseVersion reports whether the running build and the resolved
// release target refer to the same version, tolerating "studioctl/" and "v"
// prefix differences. An empty current version (unknown/dev build) never
// matches, so those builds always proceed with the update.
func isSameReleaseVersion(current, target string) bool {
	current = normalizeCompareVersion(current)
	target = normalizeCompareVersion(target)
	return current != "" && current == target
}

func normalizeCompareVersion(v string) string {
	v = strings.TrimPrefix(strings.TrimSpace(v), "studioctl/")
	return strings.TrimPrefix(v, "v")
}

func (c *SelfCommand) runInstalledCompleteInstall(
	ctx context.Context,
	studioctlPath string,
	baselineMigrations bool,
) error {
	args := c.installedSelfCommandArgs(selfCompleteInstallSubcmd)
	if baselineMigrations {
		args = append(args, "--baseline-migrations")
	}
	c.out.Verbosef("Completing installation with: %s %v", studioctlPath, args)

	// The child's output is only surfaced on failure, so check here and warn from this process.
	obsoleteTestdataDir, hadObsoleteTestdata := c.service.ObsoleteTestdataDir()

	c.out.Println("")
	resourcesSpinner := ui.NewSpinner(c.out, "Completing installation...")
	if !c.cfg.Verbose {
		resourcesSpinner.Start()
	}

	//nolint:gosec // G204: studioctlPath is the just-installed studioctl binary path.
	cmd := exec.CommandContext(ctx, studioctlPath, args...)
	output, err := cmd.CombinedOutput()
	if err != nil {
		resourcesSpinner.StopWithError("Failed to complete installation")
		msg := strings.TrimSpace(string(output))
		if msg != "" {
			return fmt.Errorf("run installed studioctl install completion: %w: %s", err, msg)
		}
		return fmt.Errorf("run installed studioctl install completion: %w", err)
	}

	resourcesSpinner.StopWithSuccess("Installation completed")
	c.out.Verbosef("Installed studioctl-server to: %s", c.cfg.StudioctlServerInstallDir())
	c.out.Verbosef("Installed localtest resources to: %s", c.cfg.DataDir)
	if hadObsoleteTestdata {
		c.warnRemovedTestdataDir(obsoleteTestdataDir)
	}
	return nil
}

// warnRemovedTestdataDir tells the user their local copy of the localtest test data is gone.
// Anything they had changed or added there stops applying, so this must not be silent.
func (c *SelfCommand) warnRemovedTestdataDir(dir string) {
	c.out.Warning(joinLines(
		"",
		"Removed the local localtest test data directory: "+dir,
		"",
		"Localtest now uses the test data built into its image, so this copy is no longer in use and",
		"any users, parties or roles you changed or added there no longer apply. To define your own",
		"test users, add them to your app in App/wwwroot/testData.json instead.",
	))
}

func (c *SelfCommand) runCompleteInstall(ctx context.Context, args []string) error {
	fs := flag.NewFlagSet("self "+selfCompleteInstallSubcmd, flag.ContinueOnError)
	var baselineMigrations bool
	fs.BoolVar(&baselineMigrations, "baseline-migrations", false, "record bundled migrations without running them")
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parsing flags: %w", err)
	}
	if fs.NArg() != 0 {
		return fmt.Errorf("%w: %s", ErrInvalidFlagValue, strings.Join(fs.Args(), " "))
	}
	if baselineMigrations {
		if err := migrations.Baseline(c.cfg); err != nil {
			return fmt.Errorf("baseline migrations: %w", err)
		}
	}
	bundle := installpkg.Bundle{
		Version:              c.cfg.Version.String(),
		BinaryPath:           "",
		ResourcesArchivePath: os.Getenv(config.EnvResourcesArchive),
	}
	obsoleteTestdataDir, hadObsoleteTestdata := c.service.ObsoleteTestdataDir()
	if err := c.service.InstallBundleResources(ctx, bundle); err != nil {
		return fmt.Errorf("install resources: %w", err)
	}
	// Only reaches the user when this runs as the top-level process; when the parent spawned us it
	// swallows our output on success and warns itself instead.
	if hadObsoleteTestdata {
		c.warnRemovedTestdataDir(obsoleteTestdataDir)
	}
	if baselineMigrations {
		return nil
	}
	if err := c.transition.RunMigrations(ctx); err != nil {
		return fmt.Errorf("run migrations: %w", err)
	}
	return nil
}

func (c *SelfCommand) installedSelfCommandArgs(subcmd string) []string {
	args := make([]string, 0, 7)
	if c.cfg.Home != "" {
		args = append(args, "--home", c.cfg.Home)
	}
	if c.cfg.SocketDir != "" {
		args = append(args, "--socket-dir", c.cfg.SocketDir)
	}
	if c.cfg.Verbose {
		args = append(args, "--verbose")
	}
	return append(args, "self", subcmd)
}

type selfUninstallFlags struct {
	yes   bool
	force bool
}

func (c *SelfCommand) runUninstall(ctx context.Context, args []string) error {
	fs := flag.NewFlagSet("self uninstall", flag.ContinueOnError)
	fs.Usage = func() {
		c.out.Print(joinLines(
			fmt.Sprintf("Usage: %s self uninstall [options]", osutil.CurrentBin()),
			"",
			fmt.Sprintf("Remove the installed %s.", osutil.CurrentBin()),
			"",
			"Options:",
			"  -y, --yes   Skip confirmation prompt",
			"  --force     Reset the environment even while others use it",
			"  -h, --help  Show this help message",
		))
	}

	var flags selfUninstallFlags
	fs.BoolVar(&flags.yes, "y", false, "Skip confirmation prompt")
	fs.BoolVar(&flags.yes, "yes", false, "Skip confirmation prompt")
	fs.BoolVar(&flags.force, "force", false, "Reset the environment even while others use it")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return nil
		}
		return fmt.Errorf("parsing flags: %w", err)
	}

	if proceed, err := c.confirmUninstallIfNeeded(ctx, flags); err != nil {
		return err
	} else if !proceed {
		return nil
	}
	release, err := c.lockUnlessEnvInUse(ctx, "self uninstall", flags.force, true)
	if err != nil {
		return err
	}
	defer release()

	if runtime.GOOS == osutil.OSWindows {
		if err := c.startWindowsUninstallHelper(ctx); err != nil {
			return err
		}
		c.out.Successf(
			"%s uninstall started. The binary will be removed after this process exits.",
			osutil.CurrentBin(),
		)
		return nil
	}

	return c.runConfirmedUninstall(ctx, c.service.UninstallBinary)
}

// lockUnlessEnvInUse refuses a self command, which stops the environment, while others use it, unless force is set.
// The returned func releases the environment lock.
func (c *SelfCommand) lockUnlessEnvInUse(
	ctx context.Context,
	command string,
	force bool,
	deletesData bool,
) (func(), error) {
	lock, err := c.transition.LockUnlessEnvInUse(ctx, command, force, deletesData)
	if err != nil {
		return nil, fmt.Errorf("%w", err)
	}
	return func() { closeLock(c.out, lock) }, nil
}

func (c *SelfCommand) runConfirmedUninstall(ctx context.Context, uninstallBinary uninstallBinaryFunc) error {
	state, err := c.transition.Prepare(ctx)
	if err != nil {
		return fmt.Errorf("prepare uninstall: %w", err)
	}
	removed := false
	defer func() {
		if !removed {
			c.transition.Restore(ctx, state, "")
		}
	}()

	if resetErr := c.transition.ResetEnvs(ctx); resetErr != nil {
		return fmt.Errorf("reset environments before uninstall: %w", resetErr)
	}
	if validateErr := c.service.ValidateHomeRemoval(); validateErr != nil {
		return fmt.Errorf("validate home directory removal: %w", validateErr)
	}

	removedHome, err := c.service.RemoveHome()
	if err != nil {
		return fmt.Errorf("remove home directory: %w", err)
	}

	result, err := uninstallBinary()
	if err != nil {
		return fmt.Errorf("self uninstall: %w", err)
	}
	removed = true

	c.out.Successf("Removed %s", result.RemovedPath)
	if result.RemovedDir != "" {
		c.out.Successf("Removed %s", result.RemovedDir)
	}
	c.out.Successf("Removed %s", removedHome)
	return nil
}

func (c *SelfCommand) confirmUninstallIfNeeded(
	ctx context.Context,
	flags selfUninstallFlags,
) (bool, error) {
	if flags.yes {
		return true, nil
	}

	input, cleanup, err := c.interactiveInput()
	if err != nil {
		return false, fmt.Errorf(
			"%w: --yes is required when no terminal input is available",
			ErrInvalidFlagValue,
		)
	}
	defer func() {
		if cleanupErr := cleanup(); cleanupErr != nil {
			c.out.Verbosef("failed to close terminal input: %v", cleanupErr)
		}
	}()

	confirmed, err := ui.Confirm(
		ctx,
		c.out,
		input,
		fmt.Sprintf("Uninstall %s and delete local data? [y/N]: ", osutil.CurrentBin()),
	)
	if err != nil {
		return false, fmt.Errorf("confirm uninstall: %w", err)
	}
	if !confirmed {
		c.out.Println("Uninstall cancelled")
		return false, nil
	}

	return true, nil
}
