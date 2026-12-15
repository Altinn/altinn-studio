//nolint:forbidigo // This dev tool uses fmt.Print for simple CLI output
package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"strings"

	"altinn.studio/devenv/pkg/processutil"
	"altinn.studio/studioctl/internal/config"
	installpkg "altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/osutil"
)

const (
	version = "v0.1.0-preview.0"

	buildDir = "build"

	localtestDir           = "../Runtime/localtest"
	appDevelopmentSkillDir = "../../agents/_skills/app-development"

	helpFlag = "--help"

	helpCmd = "help"

	dirPermDefault = 0o755
)

type distPlatform struct {
	GOOS   string
	GOARCH string
}

type distOptions struct {
	Version      string
	OutputDir    string
	ManifestPath string
	PlatformMode string
	// ToSignDir, for a release, stops before packing and copies the Windows files that need a signature there.
	ToSignDir string
	// SignedDir, for a release staged with ToSignDir, holds the signed files to pack instead of building.
	SignedDir string
	Release   bool
}

type distResult struct {
	HostBinaryPath           string
	HostResourcesArchivePath string
	Artifacts                []string
}

type distManifest struct {
	Artifacts []string `json:"artifacts"`
}

var (
	errBinaryPathIsDirectory       = errors.New("binary path is a directory")
	errInstallWindowsHostNeedsUser = errors.New("windows-host install requires -user")
	errNotRunningInWSL             = errors.New("windows-host install requires WSL")
	errUnexpectedBinaryName        = errors.New("unexpected binary name")
	errUnsupportedPlatformMode     = errors.New("unsupported platform mode")
	errSigningNeedsRelease         = errors.New("-to-sign and -signed require -release")
	errSigningDirsExclusive        = errors.New("-to-sign and -signed cannot be combined")
	errWindowsVariableEmpty        = errors.New("windows variable is empty")
)

func main() {
	if len(os.Args) < 2 {
		printUsage()
		os.Exit(1)
	}

	var err error
	switch os.Args[1] {
	case "dist":
		err = runDist(os.Args[2:])
	case "install":
		err = runInstall(os.Args[2:])
	case "clean":
		err = runClean(os.Args[2:])
	case helpCmd, "-h", helpFlag:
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
	fmt.Print(`dev - Cross-platform development tool for studioctl

Usage: go run ./cmd/dev <command> [options]

Commands:
  dist        Build/stage studioctl install artifacts
  install     Build and install studioctl (default: dev-home)
  clean       Remove build artifacts

Run 'go run ./cmd/dev <command> -h' for command-specific help.
`)
}

func runDist(args []string) error {
	fs := flag.NewFlagSet("dist", flag.ExitOnError)
	distVersion := fs.String("version", version, "Version to embed in studioctl")
	outputDir := fs.String("output", buildDir, "Output directory")
	platform := fs.String("platform", "host", "Platform set: host or all")
	manifestPath := fs.String("manifest", "", "Write JSON artifact manifest to file")
	release := fs.Bool("release", false, "Finalize release artifacts")
	toSignDir := fs.String("to-sign", "", "With -release, stage without packing and copy files to sign to DIR")
	signedDir := fs.String("signed", "", "With -release, pack a staged release with the signed files in DIR")
	fs.Usage = func() {
		fmt.Print(`Usage: go run ./cmd/dev dist [options]

Builds/stages studioctl and matching resources archives.

Options:
  -version VERSION            Version to embed in studioctl
  -output DIR                 Output directory (default: build)
  -platform host|all          Build host platform or release platform set
  -manifest FILE              Write JSON artifact manifest to file
  -release                    Add release install scripts and SHA256SUMS
  -to-sign DIR                With -release, build and stage without packing, and copy
                              the Windows files that need a signature to DIR
  -signed DIR                 With -release, pack the release staged with -to-sign in
                              -output, with the signed files from DIR
`)
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}

	_, err := buildDist(distOptions{
		Version:      *distVersion,
		OutputDir:    *outputDir,
		ManifestPath: *manifestPath,
		PlatformMode: *platform,
		ToSignDir:    *toSignDir,
		SignedDir:    *signedDir,
		Release:      *release,
	})
	return err
}

func buildDist(opts distOptions) (distResult, error) {
	if err := validateSigningOptions(opts); err != nil {
		return distResult{}, err
	}
	if opts.ManifestPath != "" {
		if err := os.Remove(opts.ManifestPath); err != nil && !errors.Is(err, os.ErrNotExist) {
			return distResult{}, fmt.Errorf("remove stale dist manifest: %w", err)
		}
	}

	platforms, err := resolveDistPlatforms(opts.PlatformMode)
	if err != nil {
		return distResult{}, err
	}

	var result distResult
	switch {
	case opts.ToSignDir != "":
		return distResult{}, stageDistForSigning(opts, platforms)
	case opts.SignedDir != "":
		result, err = packSignedDist(opts, platforms)
	default:
		result, err = buildPackedDist(opts, platforms)
	}
	if err != nil {
		return distResult{}, err
	}

	if opts.ManifestPath != "" {
		if err := writeDistManifest(opts.ManifestPath, result); err != nil {
			return distResult{}, err
		}
	}
	return result, nil
}

func buildPackedDist(opts distOptions, platforms []distPlatform) (distResult, error) {
	var result distResult
	for _, platform := range platforms {
		binaryName := distStudioctlName(platform, opts.PlatformMode)
		binaryPath, err := buildStudioctlFor(platform.GOOS, platform.GOARCH, opts.OutputDir, binaryName, opts.Version)
		if err != nil {
			return distResult{}, err
		}

		resourcesArchivePath, err := buildPlatformResources(
			platform.GOOS,
			platform.GOARCH,
			opts.OutputDir,
			opts.Version,
		)
		if err != nil {
			return distResult{}, err
		}
		result.Artifacts = append(result.Artifacts,
			binaryPath,
			resourcesArchivePath,
		)
		if platform.GOOS == runtime.GOOS && platform.GOARCH == runtime.GOARCH {
			result.HostBinaryPath = binaryPath
			result.HostResourcesArchivePath = resourcesArchivePath
		}
	}

	if !opts.Release {
		return result, nil
	}
	scripts, err := installpkg.WriteReleaseInstallScripts(opts.OutputDir, opts.Version)
	if err != nil {
		return distResult{}, fmt.Errorf("write release install scripts: %w", err)
	}
	checksums, err := installpkg.WriteReleaseChecksums(opts.OutputDir)
	if err != nil {
		return distResult{}, fmt.Errorf("write release checksums: %w", err)
	}
	result.Artifacts = append(result.Artifacts, scripts...)
	result.Artifacts = append(result.Artifacts, checksums)
	return result, nil
}

func validateSigningOptions(opts distOptions) error {
	if opts.ToSignDir == "" && opts.SignedDir == "" {
		return nil
	}
	if !opts.Release {
		return errSigningNeedsRelease
	}
	if opts.ToSignDir != "" && opts.SignedDir != "" {
		return errSigningDirsExclusive
	}
	return nil
}

// stageDistForSigning builds a release without packing it, and copies the Windows files that need a signature to
// opts.ToSignDir.
func stageDistForSigning(opts distOptions, platforms []distPlatform) error {
	for _, platform := range platforms {
		binaryName := distStudioctlName(platform, opts.PlatformMode)
		if _, err := buildStudioctlFor(
			platform.GOOS, platform.GOARCH, opts.OutputDir, binaryName, opts.Version,
		); err != nil {
			return err
		}
		if err := stagePlatformResources(platform, opts.OutputDir, opts.Version); err != nil {
			return err
		}
	}
	if _, err := installpkg.WriteReleaseInstallScripts(opts.OutputDir, opts.Version); err != nil {
		return fmt.Errorf("write release install scripts: %w", err)
	}

	files, err := installpkg.UnsignedWindowsFiles(opts.OutputDir, windowsSigningPaths(platforms, opts.PlatformMode))
	if err != nil {
		return fmt.Errorf("find files to sign: %w", err)
	}
	if err := installpkg.CopyFilesForSigning(opts.OutputDir, opts.ToSignDir, files); err != nil {
		return fmt.Errorf("copy files to sign: %w", err)
	}
	fmt.Printf("Copied %d files to sign to %s\n", len(files), opts.ToSignDir)
	return nil
}

// packSignedDist replaces the files of a release staged with -to-sign with their signed copies, then packs the
// resources archives and writes the checksums.
func packSignedDist(opts distOptions, platforms []distPlatform) (distResult, error) {
	files, err := installpkg.UnsignedWindowsFiles(opts.OutputDir, windowsSigningPaths(platforms, opts.PlatformMode))
	if err != nil {
		return distResult{}, fmt.Errorf("find files to sign: %w", err)
	}
	if replaceErr := installpkg.ReplaceWithSignedFiles(opts.OutputDir, opts.SignedDir, files); replaceErr != nil {
		return distResult{}, fmt.Errorf("use signed files: %w", replaceErr)
	}
	fmt.Printf("Replaced %d files with signed files from %s\n", len(files), opts.SignedDir)

	var result distResult
	for _, platform := range platforms {
		artifacts, packErr := packStagedPlatform(platform, opts)
		if packErr != nil {
			return distResult{}, packErr
		}
		result.Artifacts = append(result.Artifacts, artifacts...)
	}

	for _, script := range installpkg.ReleaseInstallScriptNames() {
		result.Artifacts = append(result.Artifacts, filepath.Join(opts.OutputDir, script))
	}
	checksums, err := installpkg.WriteReleaseChecksums(opts.OutputDir)
	if err != nil {
		return distResult{}, fmt.Errorf("write release checksums: %w", err)
	}
	result.Artifacts = append(result.Artifacts, checksums)
	return result, nil
}

// packStagedPlatform packs a platform's staged resources and returns its binary and resources archive.
func packStagedPlatform(platform distPlatform, opts distOptions) ([]string, error) {
	binaryPath := filepath.Join(opts.OutputDir, distStudioctlName(platform, opts.PlatformMode))
	if _, err := os.Stat(binaryPath); err != nil {
		return nil, fmt.Errorf("staged studioctl binary: %w", err)
	}

	stagedDir := stagedResourcesDir(platform, opts.OutputDir)
	archivePath, err := installpkg.ArchiveStagedResources(platform.GOOS, platform.GOARCH, stagedDir, opts.OutputDir)
	if err != nil {
		return nil, fmt.Errorf("pack staged resources: %w", err)
	}
	if err := os.RemoveAll(stagedDir); err != nil {
		return nil, fmt.Errorf("remove staged resources: %w", err)
	}
	fmt.Printf("Created %s\n", archivePath)
	return []string{binaryPath, archivePath}, nil
}

// windowsSigningPaths names the parts of a staged release, relative to the output directory, that run on Windows.
func windowsSigningPaths(platforms []distPlatform, mode string) []string {
	paths := installpkg.ReleaseInstallScriptNames()
	for _, platform := range platforms {
		if platform.GOOS != osutil.OSWindows {
			continue
		}
		paths = append(paths,
			distStudioctlName(platform, mode),
			filepath.Base(stagedResourcesDir(platform, "")),
		)
	}
	return paths
}

// stagedResourcesDir is where a release staged with -to-sign keeps a platform's resources until they are packed.
// The name has no leading dot, since the release workflow passes these files between jobs as artifacts, which leave
// out hidden files.
func stagedResourcesDir(platform distPlatform, outputDir string) string {
	return filepath.Join(outputDir, "staged-resources-"+platform.GOOS+"-"+platform.GOARCH)
}

func writeDistManifest(path string, result distResult) error {
	if err := os.MkdirAll(filepath.Dir(path), dirPermDefault); err != nil {
		return fmt.Errorf("create manifest directory: %w", err)
	}

	content, err := json.MarshalIndent(distManifest{Artifacts: result.Artifacts}, "", "  ")
	if err != nil {
		return fmt.Errorf("write dist manifest: %w", err)
	}
	content = append(content, '\n')
	if err := os.WriteFile(path, content, osutil.FilePermOwnerOnly); err != nil {
		return fmt.Errorf("write dist manifest: %w", err)
	}
	return nil
}

func resolveDistPlatforms(mode string) ([]distPlatform, error) {
	switch mode {
	case "host":
		return []distPlatform{{GOOS: runtime.GOOS, GOARCH: runtime.GOARCH}}, nil
	case "all":
		return []distPlatform{
			{GOOS: osutil.OSLinux, GOARCH: goArchAMD64},
			{GOOS: osutil.OSLinux, GOARCH: goArchARM64},
			{GOOS: osutil.OSDarwin, GOARCH: goArchAMD64},
			{GOOS: osutil.OSDarwin, GOARCH: goArchARM64},
			{GOOS: osutil.OSWindows, GOARCH: goArchAMD64},
			{GOOS: osutil.OSWindows, GOARCH: goArchARM64},
		}, nil
	default:
		return nil, fmt.Errorf("%w: %s", errUnsupportedPlatformMode, mode)
	}
}

func distStudioctlName(platform distPlatform, mode string) string {
	if mode == "host" {
		return binaryNameWithExt("studioctl", platform.GOOS)
	}
	return binaryNameWithExt("studioctl-"+platform.GOOS+"-"+platform.GOARCH, platform.GOOS)
}

func runInstall(args []string) error {
	fs := flag.NewFlagSet("install", flag.ExitOnError)
	user := fs.Bool("user", false, "Install to user directories (~/.local/bin)")
	windowsHost := fs.Bool("windows-host", false, "Install to the Windows host from WSL")
	fs.Usage = func() {
		fmt.Print(`Usage: go run ./cmd/dev install [options]

Builds studioctl and its resources archive, then installs them.

Options:
  -user           Install to user directories (~/.local/bin, ~/.altinn-studio)
  -windows-host   From WSL, stage a Windows build and install to the recommended
                  Windows user location
                  Default: install to build/dev-home/

`)
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}

	if err := validateInstallMode(*user, *windowsHost, osutil.IsWSL()); err != nil {
		return err
	}

	if *windowsHost {
		return installWindowsHostMode()
	}

	dist, err := buildDist(distOptions{
		Version:      version,
		OutputDir:    buildDir,
		ManifestPath: "",
		PlatformMode: "host",
		ToSignDir:    "",
		SignedDir:    "",
		Release:      false,
	})
	if err != nil {
		return err
	}

	return installBinary(dist.HostBinaryPath, dist.HostResourcesArchivePath, *user)
}

func buildStudioctl(goos, outputDir string) (string, error) {
	return buildStudioctlFor(
		goos,
		runtime.GOARCH,
		outputDir,
		binaryNameWithExt("studioctl", goos),
		version,
	)
}

func buildStudioctlFor(goos, goarch, outputDir, binaryName, buildVersion string) (string, error) {
	fmt.Println("Building studioctl...")
	binaryPath := filepath.Join(outputDir, binaryName)
	ldflags := "-X altinn.studio/studioctl/internal/cmd.version=" + buildVersion

	if err := goBuild(binaryPath, ldflags, "./cmd/studioctl", goos, goarch); err != nil {
		return "", fmt.Errorf("build studioctl: %w", err)
	}

	if goos == osutil.OSWindows {
		info, err := windowsVersionInfo("studioctl", "Altinn Studio CLI", buildVersion)
		if err != nil {
			return "", err
		}
		if err := stampWindowsExecutable(binaryPath, info); err != nil {
			return "", err
		}
	}
	return binaryPath, nil
}

func buildPlatformResources(goos, goarch, outputDir, buildVersion string) (archivePath string, err error) {
	err = withPublishedServer(goos, goarch, outputDir, buildVersion, func(sources installpkg.ResourcesSources) error {
		fmt.Println("Creating resources archive...")
		var archiveErr error
		archivePath, archiveErr = installpkg.CreateResourcesArchive(installpkg.ResourcesArchiveOptions{
			GOOS:      goos,
			GOARCH:    goarch,
			OutputDir: outputDir,
			Sources:   sources,
		})
		if archiveErr != nil {
			return fmt.Errorf("create resources archive: %w", archiveErr)
		}
		fmt.Printf("Created %s\n", archivePath)
		return nil
	})
	return archivePath, err
}

func stagePlatformResources(platform distPlatform, outputDir, buildVersion string) error {
	stagedDir := stagedResourcesDir(platform, outputDir)
	if err := os.RemoveAll(stagedDir); err != nil {
		return fmt.Errorf("clean staged resources: %w", err)
	}
	return withPublishedServer(
		platform.GOOS,
		platform.GOARCH,
		outputDir,
		buildVersion,
		func(sources installpkg.ResourcesSources) error {
			if err := installpkg.StageResources(sources, stagedDir); err != nil {
				return fmt.Errorf("stage resources: %w", err)
			}
			fmt.Printf("Staged %s\n", stagedDir)
			return nil
		},
	)
}

// withPublishedServer publishes studioctl-server for a platform and calls use with the sources of its resources.
func withPublishedServer(
	goos, goarch, outputDir, buildVersion string,
	use func(installpkg.ResourcesSources) error,
) (err error) {
	serverDir := filepath.Join(outputDir, "."+config.StudioctlServerName+"-"+goos+"-"+goarch)
	if removeErr := os.RemoveAll(serverDir); removeErr != nil {
		return fmt.Errorf("clean %s staging dir: %w", config.StudioctlServerName, removeErr)
	}
	defer func() {
		if removeErr := os.RemoveAll(serverDir); removeErr != nil && err == nil {
			err = fmt.Errorf("remove %s staging dir: %w", config.StudioctlServerName, removeErr)
		}
	}()

	if _, publishErr := publishStudioctlServerToDir(goos, goarch, serverDir, buildVersion); publishErr != nil {
		return publishErr
	}
	return use(installpkg.ResourcesSources{
		ServerDir:      serverDir,
		LocaltestDir:   localtestDir,
		AgentSkillDirs: []string{appDevelopmentSkillDir},
	})
}

func validateInstallMode(userInstall, windowsHost, runningInWSL bool) error {
	if !windowsHost {
		return nil
	}
	if !userInstall {
		return errInstallWindowsHostNeedsUser
	}
	if !runningInWSL {
		return errNotRunningInWSL
	}
	return nil
}

func installBinary(binaryPath, resourcesArchivePath string, userInstall bool) error {
	resourcesArchivePath, err := filepath.Abs(resourcesArchivePath)
	if err != nil {
		return fmt.Errorf("get resources archive absolute path: %w", err)
	}

	if userInstall {
		return installUserMode(binaryPath, resourcesArchivePath)
	}
	return installDevMode(binaryPath, resourcesArchivePath)
}

func installWindowsHostMode() error {
	stageDirWindows, err := windowsEnv("TEMP")
	if err != nil {
		return err
	}
	stageDirWindows = joinWindowsPath(stageDirWindows, "studioctl-dev")

	stageDirWSL, err := wslPathToUnix(stageDirWindows)
	if err != nil {
		return err
	}
	if mkdirErr := os.MkdirAll(stageDirWSL, dirPermDefault); mkdirErr != nil {
		return fmt.Errorf("create windows staging directory: %w", mkdirErr)
	}

	binaryPathWSL, err := buildStudioctl(osutil.OSWindows, stageDirWSL)
	if err != nil {
		return err
	}
	resourcesArchivePath, err := buildPlatformResources(osutil.OSWindows, runtime.GOARCH, stageDirWSL, version)
	if err != nil {
		return err
	}
	binaryPathWindows, err := windowsPath(binaryPathWSL)
	if err != nil {
		return err
	}
	resourcesArchiveWindows, err := windowsPath(resourcesArchivePath)
	if err != nil {
		return err
	}

	installDirWindows, err := recommendedWindowsInstallDir()
	if err != nil {
		return err
	}

	fmt.Println("Running Windows studioctl self install...")
	fmt.Printf("Installing to %s\n", installDirWindows)

	if err := runWindowsInstall(
		binaryPathWindows,
		resourcesArchiveWindows,
		installDirWindows,
	); err != nil {
		return fmt.Errorf("run windows self install: %w", err)
	}

	return nil
}

func installUserMode(binaryPath, resourcesArchivePath string) error {
	fmt.Println("Running studioctl self install...")

	env := []string{
		config.EnvResourcesArchive + "=" + resourcesArchivePath,
	}

	if err := runBinary(binaryPath, env, "self", "install"); err != nil {
		return fmt.Errorf("run self install: %w", err)
	}
	return nil
}

func installDevMode(binaryPath, resourcesArchivePath string) error {
	devHome, err := filepath.Abs(filepath.Join(buildDir, "dev-home"))
	if err != nil {
		return fmt.Errorf("get dev home absolute path: %w", err)
	}
	binDir := filepath.Join(devHome, "bin")

	fmt.Printf("Running studioctl self install --path %s\n", binDir)

	env := []string{
		config.EnvResourcesArchive + "=" + resourcesArchivePath,
		config.EnvHome + "=" + devHome,
	}

	if err := runBinary(binaryPath, env, "self", "install", "--path", binDir); err != nil {
		return fmt.Errorf("run self install: %w", err)
	}

	destBinary := filepath.Join(binDir, binaryNameWithExt("studioctl", runtime.GOOS))
	fmt.Printf("\nRun with: %s=%s %s <command>\n", config.EnvHome, devHome, destBinary)
	return nil
}

func runClean(args []string) error {
	fs := flag.NewFlagSet("clean", flag.ExitOnError)
	fs.Usage = func() {
		fmt.Print(`Usage: go run ./cmd/dev clean

Removes build/ and bin/ directories.
`)
	}
	if err := fs.Parse(args); err != nil {
		return fmt.Errorf("parse flags: %w", err)
	}

	dirs := []string{"build", "bin"}
	for _, dir := range dirs {
		fmt.Printf("Removing %s...\n", dir)
		if err := os.RemoveAll(dir); err != nil {
			return fmt.Errorf("remove %s: %w", dir, err)
		}
	}

	fmt.Println("Clean complete.")
	return nil
}

func binaryNameWithExt(name, goos string) string {
	if goos == osutil.OSWindows {
		return name + ".exe"
	}
	return name
}

func goBuild(output, ldflags, pkg, goos, goarch string) error {
	args := []string{"build"}
	if ldflags != "" {
		args = append(args, "-ldflags", ldflags)
	}
	args = append(args, "-o", output, pkg)

	cmd := processutil.CommandContext(context.Background(), "go", args...)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	cmd.Env = append(os.Environ(), "GOOS="+goos, "GOARCH="+goarch, "CGO_ENABLED=0")

	if err := cmd.Run(); err != nil {
		return fmt.Errorf("go build failed: %w", err)
	}
	return nil
}

func runBinary(binary string, env []string, args ...string) error {
	if err := validateStudioctlBinary(binary); err != nil {
		return err
	}

	cmd := processutil.CommandContext(context.Background(), binary, args...)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	cmd.Stdin = os.Stdin
	if len(env) > 0 {
		cmd.Env = append(os.Environ(), env...)
	}

	if err := cmd.Run(); err != nil {
		return fmt.Errorf("run binary failed: %w", err)
	}
	return nil
}

func validateStudioctlBinary(binary string) error {
	absBinary, err := filepath.Abs(binary)
	if err != nil {
		return fmt.Errorf("resolve binary path: %w", err)
	}

	info, err := os.Stat(absBinary)
	if err != nil {
		return fmt.Errorf("stat binary: %w", err)
	}
	if info.IsDir() {
		return fmt.Errorf("%w: %s", errBinaryPathIsDirectory, absBinary)
	}
	if !isStudioctlBinaryName(filepath.Base(absBinary)) {
		return fmt.Errorf("%w: %s", errUnexpectedBinaryName, absBinary)
	}

	return nil
}

func isStudioctlBinaryName(name string) bool {
	return name == "studioctl" || name == "studioctl.exe"
}

func recommendedWindowsInstallDir() (string, error) {
	localAppData, err := windowsEnv("LOCALAPPDATA")
	if err != nil {
		return "", err
	}
	return joinWindowsPath(localAppData, "Programs", "studioctl"), nil
}

func windowsEnv(name string) (string, error) {
	out, err := commandOutput("cmd.exe", "/c", "echo", "%"+name+"%")
	if err != nil {
		return "", fmt.Errorf("read Windows %s: %w", name, err)
	}
	if out == "" || out == "%"+name+"%" {
		return "", fmt.Errorf("read Windows %s: %w", name, errWindowsVariableEmpty)
	}
	return out, nil
}

func wslPathToUnix(path string) (string, error) {
	out, err := commandOutput("wslpath", "-u", path)
	if err != nil {
		return "", fmt.Errorf("convert Windows path to WSL path: %w", err)
	}
	return out, nil
}

func windowsPath(path string) (string, error) {
	out, err := commandOutput("wslpath", "-w", path)
	if err != nil {
		return "", fmt.Errorf("convert WSL path to Windows path: %w", err)
	}
	return out, nil
}

func commandOutput(name string, args ...string) (string, error) {
	cmd := processutil.CommandContext(context.Background(), name, args...)
	output, err := cmd.Output()
	if err != nil {
		return "", fmt.Errorf("run command %q: %w", name, err)
	}
	return strings.TrimSpace(string(output)), nil
}

func runWindowsInstall(binaryPath, resourcesArchivePath, installDir string) error {
	script := fmt.Sprintf(
		"$env:%s = %s; & %s self install --path %s",
		config.EnvResourcesArchive,
		powerShellSingleQuoted(resourcesArchivePath),
		powerShellSingleQuoted(binaryPath),
		powerShellSingleQuoted(installDir),
	)

	cmd := processutil.CommandContext(context.Background(), "powershell.exe", "-NoProfile", "-Command", script)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	cmd.Stdin = os.Stdin

	if err := cmd.Run(); err != nil {
		return fmt.Errorf("run PowerShell install command: %w", err)
	}

	return nil
}

func powerShellSingleQuoted(value string) string {
	return "'" + strings.ReplaceAll(value, "'", "''") + "'"
}

func joinWindowsPath(base string, elems ...string) string {
	parts := []string{strings.TrimRight(base, `\/`)}
	for _, elem := range elems {
		trimmed := strings.Trim(elem, `\/`)
		if trimmed != "" {
			parts = append(parts, trimmed)
		}
	}
	return strings.Join(parts, `\`)
}
