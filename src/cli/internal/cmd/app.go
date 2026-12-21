package cmd

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net/url"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/appcontainers"
	"altinn.studio/studioctl/internal/appimage"
	"altinn.studio/studioctl/internal/auth"
	appsvc "altinn.studio/studioctl/internal/cmd/app"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/containerclient"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/envtopology"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studio"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// AppCommand implements the 'app' subcommand.
type AppCommand struct {
	out     *ui.Output
	cfg     *config.Config
	logs    *appLogsCommand
	ps      *AppPsCommand
	run     *RunCommand
	stop    *StopCommand
	server  studioctlServerAccess
	service *appsvc.Service
	// probeLocaltest reports a running localtest that studioctl did not start, and otherwise returns the
	// environment's OTLP endpoint, empty while no collector runs. Nil skips both checks.
	probeLocaltest  func(context.Context, envtopology.Local) (string, error)
	containerClient containerclient.Connect
	// localRuns decides the setup of a local run, which studioctl-server does with Designer's rules.
	localRuns appsvc.LocalRunAcceptor
}

const (
	appLogsSubcommand = "logs"
	cloneEnvFlagName  = "env"
)

var (
	errAppUpgradeFailed         = errors.New("upgrade failed")
	errCloneEnvironmentMismatch = errors.New("repository URL environment conflicts with --env")
)

type appBuildOutput struct {
	ImageTag   string `json:"imageTag"`
	Pushed     bool   `json:"pushed"`
	JSONOutput bool   `json:"-"`
}

type appBuildFlags struct {
	appPath    string
	mode       string
	imageTag   string
	push       bool
	jsonOutput bool
}

type cloneSource struct {
	org  string
	repo string
	env  string
}

func (o appBuildOutput) PrintImage(out *ui.Output) error {
	if o.JSONOutput {
		return nil
	}
	out.Printlnf("Image: %s", o.ImageTag)
	return nil
}

func (o appBuildOutput) PrintFinal(out *ui.Output) error {
	if o.JSONOutput {
		return printJSONOutput(out, "app build", o)
	}
	if o.Pushed {
		out.Printlnf("Pushed: %s", o.ImageTag)
	}
	return nil
}

// NewAppCommand creates a new app command.
func NewAppCommand(cfg *config.Config, out *ui.Output, containerClient containerclient.Connect) *AppCommand {
	service := appsvc.NewService(cfg)
	return &AppCommand{
		out:     out,
		cfg:     cfg,
		logs:    newAppLogsCommand(cfg, out, service, containerClient),
		ps:      newAppPsCommand(cfg, out, service),
		run:     newRunCommand(cfg, out, service, containerClient),
		stop:    newStopCommand(cfg, out, service, containerClient),
		server:  newStudioctlServerAccess(cfg),
		service: service,

		localRuns: studioctlserver.NewClient(cfg),

		probeLocaltest: func(ctx context.Context, topology envtopology.Local) (string, error) {
			return probeLocaltestRuntime(ctx, out, containerClient, topology)
		},
		containerClient: containerClient,
	}
}

// Name returns the command name.
func (c *AppCommand) Name() string { return "app" }

// Synopsis returns a short description.
func (c *AppCommand) Synopsis() string { return "Manage Altinn app" }

// Usage returns the full help text.
func (c *AppCommand) Usage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s app <subcommand> [options]", osutil.CurrentBin()),
		"",
		"Manage Altinn apps.",
		"",
		"Subcommands:",
		"  build     Build an app container image",
		"  clone     Clone an app repository from Altinn Studio",
		"  env       Print app environment for local development",
		"  logs      Stream app logs",
		"  maskinporten  Store the Maskinporten client the app uses for local runs",
		"  ps        List running apps",
		"  run       Run app locally",
		"  stop      Stop running apps",
		"  update    Update Altinn.App NuGet packages and frontend",
		"  upgrade   Upgrade app structure",
		"",
		fmt.Sprintf("Run '%s app <subcommand> --help' for more information.", osutil.CurrentBin()),
	)
}

// Run executes the command.
func (c *AppCommand) Run(ctx context.Context, args []string) error {
	if len(args) == 0 {
		c.out.Print(c.Usage())
		return nil
	}

	subCmd := args[0]
	subArgs := args[1:]

	switch subCmd {
	case "build":
		return c.runBuild(ctx, subArgs)
	case "clone":
		return c.runClone(ctx, subArgs)
	case "env":
		return c.runEnv(ctx, subArgs)
	case appLogsSubcommand:
		return c.logs.run(ctx, subArgs)
	case appMaskinportenSubcommand:
		return c.runMaskinporten(ctx, subArgs)
	case "ps":
		return c.ps.RunWithCommandPath(ctx, subArgs, "app ps")
	case "run":
		return c.run.RunWithCommandPath(ctx, subArgs, "app run")
	case "stop":
		return c.stop.RunWithCommandPath(ctx, subArgs, "app stop")
	case "update":
		return c.runUpdate(ctx, subArgs)
	case "upgrade":
		return c.runUpgrade(ctx, subArgs)
	case "-h", flagHelp, helpSubcmd:
		c.out.Print(c.Usage())
		return nil
	default:
		return fmt.Errorf("%w: %s", ErrUnknownSubcommand, subCmd)
	}
}

func (c *AppCommand) runBuild(ctx context.Context, args []string) error {
	flags, help, err := c.parseAppBuildFlags(args)
	if err != nil {
		return err
	}
	if help {
		c.out.Print(c.appBuildUsage())
		return nil
	}

	result, err := c.service.ResolveTarget(ctx, flags.appPath)
	if err != nil {
		if errors.Is(err, repocontext.ErrAppNotFound) {
			return fmt.Errorf("%w: run from an app directory or use -p to specify path", ErrNoAppFound)
		}
		return fmt.Errorf("detect app: %w", err)
	}

	var studioDefault *appimage.DefaultDockerfile
	if !appimage.HasDockerfile(result.AppRoot) {
		if studioDefault, err = c.defaultDockerfile(ctx, result.AppRoot); err != nil {
			return err
		}
	}
	spec, err := appimage.BuildSpecForApp(result, flags.imageTag, studioDefault)
	if err != nil {
		return fmt.Errorf("build docker image spec: %w", err)
	}
	cleanupDockerfile, err := appimage.MaterializeDockerfile(&spec)
	if err != nil {
		return fmt.Errorf("materialize dockerfile: %w", err)
	}
	defer cleanupGeneratedDockerfile(c.out, cleanupDockerfile)

	client, err := c.containerClient(ctx)
	if err != nil {
		return fmt.Errorf("connect to container runtime: %w", err)
	}

	c.out.Verbosef("Building app image %s", spec.ImageTag)
	if err := client.Build(ctx, spec.ContextPath, spec.Dockerfile, spec.ImageTag, spec.Build); err != nil {
		return fmt.Errorf("build app image: %w", err)
	}
	output := appBuildOutput{ImageTag: spec.ImageTag, Pushed: false, JSONOutput: flags.jsonOutput}
	if err := output.PrintImage(c.out); err != nil {
		return err
	}

	if flags.push {
		c.out.Verbosef("Pushing app image %s", spec.ImageTag)
		if err := client.Push(ctx, spec.ImageTag); err != nil {
			return fmt.Errorf("push app image: %w", err)
		}
		output.Pushed = true
	}

	return output.PrintFinal(c.out)
}

// defaultDockerfile is Studio's default Dockerfile for an app without a Dockerfile at its root, as studioctl-server
// gives it from the app's files.
func (c *AppCommand) defaultDockerfile(ctx context.Context, appRoot string) (*appimage.DefaultDockerfile, error) {
	if c.cfg == nil {
		return nil, errStudioctlConfigRequired
	}
	if err := c.server.ensure(ctx); err != nil {
		return nil, startStudioctlServerError(err)
	}
	dockerfile, err := appsvc.ResolveDefaultDockerfile(ctx, c.out, c.localRuns, appRoot)
	if err != nil {
		return nil, err //nolint:wrapcheck // ResolveDefaultDockerfile says what is wrong, for the developer.
	}
	c.out.Verbosef("The app has no Dockerfile. Building it with Studio's default for %s", dockerfile.Line)
	return dockerfile, nil
}

func (c *AppCommand) parseAppBuildFlags(args []string) (appBuildFlags, bool, error) {
	fs := flag.NewFlagSet("app build", flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	var flags appBuildFlags
	fs.StringVar(&flags.appPath, "p", "", "App directory path")
	fs.StringVar(&flags.appPath, "path", "", "App directory path")
	fs.StringVar(&flags.mode, "m", runModeContainer, "Build mode")
	fs.StringVar(&flags.mode, "mode", runModeContainer, "Build mode")
	fs.StringVar(&flags.imageTag, "image-tag", "", "App container image tag")
	fs.BoolVar(&flags.push, "push", false, "Push app container image after build")
	fs.BoolVar(&flags.jsonOutput, "json", false, "Output as JSON")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return flags, true, nil
		}
		return flags, false, fmt.Errorf("parsing flags: %w", err)
	}
	if flags.mode != runModeContainer {
		return flags, false, fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.mode)
	}
	if flags.push && flags.imageTag == "" {
		return flags, false, fmt.Errorf("%w: --push requires --image-tag", ErrInvalidFlagValue)
	}

	return flags, false, nil
}

func (c *AppCommand) appBuildUsage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s app build [-p PATH] [--image-tag IMAGE] [--push]", osutil.CurrentBin()),
		"",
		"Builds an Altinn app container image.",
		"",
		"Options:",
		"  -p, --path PATH       Specify app directory (overrides auto-detect)",
		"  -m, --mode MODE       Build mode: container (default: container)",
		"  --image-tag IMAGE     App container image tag",
		"  --push                Push app container image after build",
		"  --json                Output as JSON",
		"  -h, --help            Show this help",
	)
}

type appEnvFlags struct {
	appPath        string
	devFrontend    bool
	jsonOutput     bool
	randomHostPort bool
	// runtimeVersion is the runtime version of the app's libraries that the developer names, or zero.
	runtimeVersion runtimeVersionFlag
}

func (c *AppCommand) runEnv(ctx context.Context, args []string) error {
	flags, help, err := c.parseAppEnvFlags(args)
	if err != nil {
		return err
	}
	if help {
		c.out.Print(c.appEnvUsage())
		return nil
	}

	result, err := repocontext.DetectFromCwd(ctx, flags.appPath)
	if err != nil {
		return fmt.Errorf("detect app: %w", err)
	}
	if !result.InAppRepo {
		return fmt.Errorf("%w: run from an app directory or use -p to specify path", ErrNoAppFound)
	}

	topology, err := envlocaltest.RecordedTopology(c.cfg)
	if err != nil {
		return fmt.Errorf("read localtest port: %w", err)
	}

	// The app libraries run `app env --json` whenever an app starts in Development and studioctl is installed,
	// and apply what it prints. With app-localtest running instead of studioctl's environment, that would
	// point the app at the wrong ports, so the command fails and the app keeps its own configuration.
	var otlpEndpoint string
	if c.probeLocaltest != nil {
		if otlpEndpoint, err = c.probeLocaltest(ctx, topology); err != nil {
			return err
		}
	}
	if c.cfg == nil {
		return errStudioctlConfigRequired
	}
	if ensureErr := c.server.ensure(ctx); ensureErr != nil {
		return startStudioctlServerError(ensureErr)
	}
	setup, err := appsvc.ResolveLocalSetup(ctx, c.out, c.localRuns, result.AppRoot, int(flags.runtimeVersion))
	if err != nil {
		return err //nolint:wrapcheck // ResolveLocalSetup says what is wrong, for the developer.
	}
	spec, err := c.service.BuildDotnetRunSpec(
		ctx,
		result.AppRoot,
		nil,
		nil,
		topology,
		appsvc.DotnetRunOptions{
			OTLPEndpoint:            otlpEndpoint,
			AppFrontendAssetBaseUrl: appEnvFrontendAssetBaseURL(topology, flags),
			RandomHostPort:          flags.randomHostPort,
			Setup:                   setup,
		},
	)
	if err != nil {
		return fmt.Errorf("build app environment: %w", err)
	}

	return printAppEnv(c.out, spec.Env, flags.jsonOutput)
}

// localtestProbeTimeout bounds the container runtime probe, which app startup waits on. Detecting the runtime
// alone can take half a second, and the app libraries give the whole of `app env` three seconds.
const localtestProbeTimeout = 2 * time.Second

// probeLocaltestRuntime returns ErrLegacyLocaltestRunning when a localtest that studioctl did not start is running,
// and otherwise the environment's OTLP endpoint, empty while no collector runs. Both checks share one client and one
// timeout. A container runtime that cannot be reached or inspected has neither.
func probeLocaltestRuntime(
	ctx context.Context,
	out *ui.Output,
	connect containerclient.Connect,
	topology envtopology.Local,
) (string, error) {
	ctx, cancel := context.WithTimeout(ctx, localtestProbeTimeout)
	defer cancel()

	client, err := connect(ctx)
	if err != nil {
		return "", nil
	}

	err = envlocaltest.CheckForLegacyLocaltest(ctx, client)
	if errors.Is(err, envlocaltest.ErrLegacyLocaltestRunning) {
		return "", fmt.Errorf("app env: %w", err)
	}
	endpoint, err := envlocaltest.CollectorEndpoint(ctx, client, topology)
	if err != nil {
		out.Verbosef("no OpenTelemetry collector: %v", err)
	}
	return endpoint, nil
}

func (c *AppCommand) parseAppEnvFlags(args []string) (appEnvFlags, bool, error) {
	fs := flag.NewFlagSet("app env", flag.ContinueOnError)
	fs.SetOutput(io.Discard)

	var flags appEnvFlags
	fs.StringVar(&flags.appPath, "p", "", "App directory path")
	fs.StringVar(&flags.appPath, "path", "", "App directory path")
	fs.StringVar(&flags.appPath, "project", "", "App project or directory path")
	fs.BoolVar(&flags.devFrontend, "dev-frontend", false, "Use frontend dev server assets")
	fs.BoolVar(&flags.jsonOutput, "json", false, "Output as JSON")
	fs.BoolVar(&flags.randomHostPort, "random-host-port", true, "Use a random host port")
	fs.Var(&flags.runtimeVersion, "runtime-version", "Runtime version of the app's libraries")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return flags, true, nil
		}
		return flags, false, fmt.Errorf("parsing flags: %w", err)
	}

	return flags, false, nil
}

func appEnvFrontendAssetBaseURL(topology envtopology.Local, flags appEnvFlags) string {
	if !flags.devFrontend {
		return ""
	}
	return topology.PublicBaseURL(envtopology.ComponentFrontendDevServer)
}

func (c *AppCommand) appEnvUsage() string {
	return joinLines(
		fmt.Sprintf(
			"Usage: %s app env [-p PATH] [--project PATH] [--random-host-port] [--dev-frontend] [--runtime-version N] [--json]",
			osutil.CurrentBin(),
		),
		"",
		"Prints the local development environment that studioctl uses to run an app.",
		"",
		"Options:",
		"  -p, --path PATH       App directory path",
		"  --project PATH        App project or directory path",
		"  --random-host-port    Use a random host port (default: true)",
		"  --dev-frontend        Use frontend dev server assets",
		runtimeVersionUsage,
		"  --json                Output as JSON",
		"  -h, --help            Show this help",
	)
}

func printAppEnv(out *ui.Output, env []string, jsonOutput bool) error {
	if jsonOutput {
		return printJSONOutput(out, "app env", envMap(env))
	}
	for _, entry := range env {
		out.Println(entry)
	}
	return nil
}

// The JSON shape from `studioctl app env --json` is consumed by Altinn.App.Api
// during local Development startup. Keep it as a flat string map of environment
// variable names to values; add new keys freely, but coordinate renames/removals
// with app-lib compatibility.
func envMap(env []string) map[string]string {
	values := make(map[string]string, len(env))
	for _, entry := range env {
		key, value, ok := strings.Cut(entry, "=")
		if ok && key != "" {
			values[key] = value
		}
	}
	return values
}

func (c *AppCommand) runUpdate(ctx context.Context, args []string) error {
	fs := flag.NewFlagSet("app update", flag.ContinueOnError)
	var appPath string
	var allowMajor bool
	fs.StringVar(&appPath, "p", "", "App directory path")
	fs.StringVar(&appPath, "path", "", "App directory path")
	fs.BoolVar(&allowMajor, "allow-major", false, "Allow major version updates")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return nil
		}
		return fmt.Errorf("parsing flags: %w", err)
	}

	result, err := c.service.ResolveUpdateTarget(ctx, appPath)
	if err != nil {
		if errors.Is(err, repocontext.ErrAppNotFound) {
			return fmt.Errorf("%w: run from an app directory or use -p to specify path", ErrNoAppFound)
		}
		return fmt.Errorf("detect app: %w", err)
	}

	c.out.Printlnf("App found: %s", result.AppPath)
	c.out.Println("")

	c.out.Println("App update not yet implemented.")
	c.out.Println("")
	c.out.Println("To update manually:")
	c.out.Println("  1. Update NuGet packages in App/App.csproj")
	c.out.Println("  2. Run 'dotnet restore'")

	return nil
}

func (c *AppCommand) runUpgrade(ctx context.Context, args []string) error {
	flags, help, err := c.parseAppUpgradeFlags(args)
	if err != nil {
		return err
	}
	if help {
		c.out.Print(c.appUpgradeUsage())
		return nil
	}

	detection, err := repocontext.DetectFromCwd(ctx, flags.appPath)
	if err != nil {
		return fmt.Errorf("detect app: %w", err)
	}
	if !detection.InAppRepo {
		return fmt.Errorf("%w: run from an app directory or use -p to specify path", ErrNoAppFound)
	}

	if ensureErr := c.server.ensure(ctx); ensureErr != nil {
		return startStudioctlServerError(ensureErr)
	}

	progress := appsvc.NewUpgradeProgress(c.out)
	upgrade := studioctlserver.AppUpgrade{
		OnProgress:               nil,
		ProjectFolder:            detection.AppRoot,
		StudioRoot:               "",
		Kind:                     flags.kind,
		ConvertPackageReferences: false,
		AllowDirty:               flags.allowDirty,
		IncludeReport:            true,
		DryRun:                   flags.dryRun,
	}
	if detection.InStudioRepo && (flags.kind == "" || flags.kind == appUpgradeKindV9) {
		upgrade.ConvertPackageReferences = true
		upgrade.StudioRoot = detection.StudioRoot
	}

	if !flags.jsonOutput && c.out.CanRedraw() {
		upgrade.OnProgress = progress.Update
	}
	result, err := c.server.client.UpgradeApp(ctx, upgrade)
	progress.Clear()
	if err != nil {
		return fmt.Errorf("upgrade app: %w", err)
	}
	if flags.jsonOutput {
		if err := printUpgradeJSON(c.out, result, flags.summary); err != nil {
			return err
		}
	} else {
		appsvc.PrintUpgradeResult(c.out, result, flags.verbose || c.cfg.Verbose)
	}
	if result.Failed() {
		return fmt.Errorf("%w with exit code %d", errAppUpgradeFailed, result.ExitCode)
	}
	return nil
}

// Keep the same report and exitCode in both JSON modes. Fall back to the
// execution log when talking to a server that predates structured reports.
func printUpgradeJSON(out *ui.Output, result studioctlserver.AppUpgradeResult, summary bool) error {
	if summary && result.Report != nil {
		return printJSONOutput(out, "app upgrade", struct {
			Report   *studioctlserver.AppUpgradeReport `json:"report"`
			ExitCode int                               `json:"exitCode"`
		}{Report: result.Report, ExitCode: result.ExitCode})
	}
	return printJSONOutput(out, "app upgrade", result)
}

type appUpgradeFlags struct {
	appPath    string
	kind       string
	allowDirty bool
	dryRun     bool
	verbose    bool
	summary    bool
	jsonOutput bool
}

const (
	appUpgradeKindFrontendV4 = "frontend-v4"
	appUpgradeKindBackendV8  = "backend-v8"
	appUpgradeKindV9         = "v9"
)

func (c *AppCommand) parseAppUpgradeFlags(args []string) (appUpgradeFlags, bool, error) {
	fs := flag.NewFlagSet("app upgrade", flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	var flags appUpgradeFlags
	fs.StringVar(&flags.appPath, "p", "", "App directory path")
	fs.StringVar(&flags.appPath, "path", "", "App directory path")
	fs.BoolVar(&flags.dryRun, "dry-run", false, "Preview without applying or staging changes")
	fs.BoolVar(&flags.verbose, "verbose", false, "Include migration details")
	fs.BoolVar(&flags.verbose, "v", false, "Include migration details")
	fs.BoolVar(&flags.summary, "summary", false, "Omit the execution log from JSON")
	fs.BoolVar(&flags.allowDirty, "allow-dirty", false, "Upgrade even with uncommitted local changes")
	fs.BoolVar(&flags.jsonOutput, "json", false, "Output as JSON")

	if len(args) > 0 && !strings.HasPrefix(args[0], "-") {
		flags.kind = args[0]
		args = args[1:]
	}

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return flags, true, nil
		}
		return flags, false, fmt.Errorf("parsing flags: %w", err)
	}

	if flags.summary && !flags.jsonOutput {
		return flags, false, fmt.Errorf("%w: --summary requires --json", ErrInvalidFlagValue)
	}
	remaining := fs.Args()
	if flags.kind == "" && len(remaining) == 0 {
		return flags, false, nil
	}
	if flags.kind == "" && len(remaining) == 1 {
		flags.kind = remaining[0]
	} else if len(remaining) > 0 {
		return flags, false, fmt.Errorf("%w: usage: %s", ErrInvalidFlagValue, c.appUpgradeUsageLine())
	}
	if !isSupportedAppUpgradeKind(flags.kind) {
		return flags, false, fmt.Errorf("%w: %s", ErrInvalidFlagValue, flags.kind)
	}
	return flags, false, nil
}

func isSupportedAppUpgradeKind(kind string) bool {
	return kind == appUpgradeKindFrontendV4 || kind == appUpgradeKindBackendV8 ||
		kind == appUpgradeKindV9
}

func (c *AppCommand) appUpgradeUsageLine() string {
	return osutil.CurrentBin() + " app upgrade [frontend-v4|backend-v8|v9] [-p PATH] [--allow-dirty] [--dry-run] [--verbose | --json [--summary]]"
}

func (c *AppCommand) appUpgradeUsage() string {
	return joinLines(
		"Usage: "+c.appUpgradeUsageLine(),
		"",
		"Upgrades an Altinn app one step at a time. Without a kind, studioctl reads the app directory",
		"and selects backend-v8 for v7, frontend-v4 for frontend 3, or v9 for v8 and v9 apps.",
		"Only the v9 upgrade in an Altinn Studio repo converts package references to project references.",
		"",
		"Options:",
		"  -p, --path PATH             Specify app directory (overrides auto-detect)",
		"  --allow-dirty               Allow updating when the repository contains modified or untracked files.",
		"  --dry-run                   Plan and check the upgrade without changing or staging app files.",
		"  -v, --verbose               Include individual migration messages.",
		"  --json                      Output the report, exitCode and migration log as JSON.",
		"  --summary                   With --json, return only the report and exitCode.",
		"  -h, --help                  Show this help",
	)
}

func (c *AppCommand) runClone(ctx context.Context, args []string) error {
	fs := flag.NewFlagSet("app clone", flag.ContinueOnError)
	var env string
	fs.StringVar(&env, cloneEnvFlagName, auth.DefaultEnv, "Environment name (prod, dev, staging, local)")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return nil
		}
		return fmt.Errorf("parsing flags: %w", err)
	}

	remaining := fs.Args()
	if len(remaining) == 0 {
		return fmt.Errorf(
			"%w: usage: %s app clone [--env ENV] <org/repo|repository-url> [destination]",
			ErrMissingArgument,
			osutil.CurrentBin(),
		)
	}
	if len(remaining) > 2 || (len(remaining) == 2 && isCloneFlag(remaining[1])) {
		return fmt.Errorf(
			"%w: flags must be specified before the repository; expected at most one destination",
			ErrInvalidFlagValue,
		)
	}

	source, parseErr := parseCloneSource(remaining[0])
	if parseErr != nil {
		return parseErr
	}
	envSet := false
	fs.Visit(func(f *flag.Flag) {
		if f.Name == cloneEnvFlagName {
			envSet = true
		}
	})
	env, err := resolveCloneEnvironment(env, envSet, source.env)
	if err != nil {
		return err
	}

	dest := source.repo
	if len(remaining) > 1 {
		dest = remaining[1]
	}

	host, err := c.service.ResolveHost(env)
	if err != nil {
		if errors.Is(err, appsvc.ErrNotLoggedIn) {
			return fmt.Errorf("%w: %s (run '%s auth login --env %s')", ErrNotLoggedIn, env, osutil.CurrentBin(), env)
		}
		return fmt.Errorf("resolve host: %w", err)
	}

	c.out.Verbosef("Cloning %s/%s from %s...", source.org, source.repo, host)

	result, err := c.service.Clone(ctx, appsvc.CloneRequest{
		Env:         env,
		Org:         source.org,
		Repo:        source.repo,
		Destination: dest,
	})
	if err != nil {
		return mapCloneError(err, env, source.org, source.repo, host, dest)
	}

	c.out.Successf("Cloned to %s", result.AbsPath)
	c.out.Println("")
	c.out.Println("Next steps:")
	c.out.Printlnf("  cd %s && %s env up", dest, osutil.CurrentBin())

	return nil
}

func isCloneFlag(value string) bool {
	return value == "-env" || value == "--env" ||
		strings.HasPrefix(value, "-env=") || strings.HasPrefix(value, "--env=") ||
		value == "-h" || value == "--help"
}

func parseCloneSource(value string) (cloneSource, error) {
	repositoryURL, err := url.Parse(value)
	if err != nil {
		return cloneSource{}, invalidCloneSource(value)
	}
	if !repositoryURL.IsAbs() && repositoryURL.Host == "" {
		org, repo, parseErr := parseOrgRepo(value)
		return cloneSource{org: org, repo: repo, env: ""}, parseErr
	}
	return parseStudioRepositoryURL(repositoryURL, value)
}

func parseStudioRepositoryURL(repositoryURL *url.URL, value string) (cloneSource, error) {
	if repositoryURL.User != nil || repositoryURL.RawQuery != "" || repositoryURL.Fragment != "" ||
		repositoryURL.Port() != "" {
		return cloneSource{}, invalidCloneSource(value)
	}
	env := auth.EnvForHost(repositoryURL.Hostname())
	if env == "" || !strings.EqualFold(repositoryURL.Host, auth.HostForEnv(env)) ||
		!strings.EqualFold(repositoryURL.Scheme, auth.SchemeForEnv(env)) {
		return cloneSource{}, invalidCloneSource(value)
	}

	parts := strings.Split(repositoryURL.EscapedPath(), "/")
	if len(parts) != 4 || parts[0] != "" || parts[1] != "repos" {
		return cloneSource{}, invalidCloneSource(value)
	}
	org, repo, err := parseStudioRepositoryPath(parts[2], parts[3])
	if err != nil {
		return cloneSource{}, invalidCloneSource(value)
	}

	return cloneSource{org: org, repo: repo, env: env}, nil
}

func parseStudioRepositoryPath(escapedOrg, escapedRepo string) (string, string, error) {
	org, orgErr := url.PathUnescape(escapedOrg)
	repo, repoErr := url.PathUnescape(strings.TrimSuffix(escapedRepo, ".git"))
	if orgErr != nil || repoErr != nil || org == "" || repo == "" ||
		strings.Contains(org, "/") || strings.Contains(repo, "/") {
		return "", "", ErrInvalidRepoFormat
	}
	return org, repo, nil
}

func resolveCloneEnvironment(flagEnv string, envSet bool, inferredEnv string) (string, error) {
	if inferredEnv == "" {
		return flagEnv, nil
	}
	if envSet && flagEnv != inferredEnv {
		return "", fmt.Errorf(
			"%w: --env %s, URL environment %s",
			errCloneEnvironmentMismatch,
			flagEnv,
			inferredEnv,
		)
	}
	return inferredEnv, nil
}

func invalidCloneSource(value string) error {
	return fmt.Errorf(
		"%w: %q (expected org/repo or a Studio repository URL ending in /repos/org/repo[.git])",
		ErrInvalidRepoFormat,
		value,
	)
}

func mapCloneError(err error, env, org, repo, host, dest string) error {
	switch {
	case errors.Is(err, appsvc.ErrNotLoggedIn):
		return fmt.Errorf("%w: %s (run '%s auth login --env %s')", ErrNotLoggedIn, env, osutil.CurrentBin(), env)
	case errors.Is(err, studio.ErrRepoNotFound):
		return fmt.Errorf("%w: %s/%s on %s", studio.ErrRepoNotFound, org, repo, host)
	case errors.Is(err, studio.ErrDestinationExists):
		return fmt.Errorf("%w: %s", studio.ErrDestinationExists, dest)
	case errors.Is(err, studio.ErrUnauthorized):
		return fmt.Errorf("%w (run '%s auth login --env %s')", ErrInvalidToken, osutil.CurrentBin(), env)
	default:
		return fmt.Errorf("clone failed: %w", err)
	}
}

// parseOrgRepo parses "org/repo" format.
func parseOrgRepo(s string) (org, repo string, err error) {
	parts := strings.SplitN(s, "/", 2)
	if len(parts) != 2 || parts[0] == "" || parts[1] == "" {
		return "", "", fmt.Errorf("%w: %q (expected org/repo)", ErrInvalidRepoFormat, s)
	}
	return parts[0], parts[1], nil
}

// AppContainersCommand is a hidden command used by studioctl-server for container runtime discovery.
type AppContainersCommand struct {
	out             *ui.Output
	containerClient containerclient.Connect
}

// NewAppContainersCommand creates a hidden app-container discovery command.
func NewAppContainersCommand(
	_ *config.Config,
	out *ui.Output,
	containerClient containerclient.Connect,
) *AppContainersCommand {
	return &AppContainersCommand{out: out, containerClient: containerClient}
}

// Name returns the command name.
func (c *AppContainersCommand) Name() string { return "__app-containers" }

// Synopsis returns a short description.
func (c *AppContainersCommand) Synopsis() string { return "List app containers" }

// Usage returns the full help text.
func (c *AppContainersCommand) Usage() string { return "" }

// Run executes the command.
func (c *AppContainersCommand) Run(ctx context.Context, _ []string) error {
	client, err := c.containerClient(ctx)
	if err != nil {
		return fmt.Errorf("connect to container runtime: %w", err)
	}

	candidates, err := appcontainers.Discover(ctx, client)
	if err != nil {
		return fmt.Errorf("discover app containers: %w", err)
	}

	data, err := json.Marshal(candidates)
	if err != nil {
		return fmt.Errorf("encode app-container candidates: %w", err)
	}
	c.out.Println(string(data))
	return nil
}
