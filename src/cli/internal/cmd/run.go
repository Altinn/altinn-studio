package cmd

import (
	"bytes"
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"time"

	containerruntime "altinn.studio/devenv/pkg/container"
	containertypes "altinn.studio/devenv/pkg/container/types"
	"altinn.studio/devenv/pkg/processutil"
	"altinn.studio/devenv/pkg/resource"
	"altinn.studio/devenv/pkg/resource/executor"
	"altinn.studio/studioctl/internal/appcontainers"
	"altinn.studio/studioctl/internal/appimage"
	"altinn.studio/studioctl/internal/appsecrets"
	appsvc "altinn.studio/studioctl/internal/cmd/app"
	appsupport "altinn.studio/studioctl/internal/cmd/apps"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/containerclient"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/envtopology"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
	"altinn.studio/studioctl/internal/ui/resourcegraph"
)

const (
	runModeProcess                    = "process"
	runModeContainer                  = "container"
	foregroundContainerCleanupTimeout = 15 * time.Second
	dotnetShutdownTimeout             = 10 * time.Second
	studioctlServerCleanupTimeout     = 2 * time.Second
	defaultAppStartupTimeout          = 30 * time.Second
	appStartupPollInterval            = 500 * time.Millisecond
	maxAppLogCreateAttempts           = 3
)

var (
	errAppContainerEndpointUnavailable = errors.New("app container endpoint unavailable")
	errAppContainerExited              = errors.New("app container exited")
	errAppContainerStoppedBeforeReady  = errors.New("app container stopped before becoming reachable through localtest")
	errAppExitedBeforeReady            = errors.New("app exited before becoming reachable through localtest")
	errAppLogCreateCollision           = errors.New("too many app log files created concurrently")
	errAppRunStopped                   = errors.New("app run stopped")
	errAppStartupTimedOut              = errors.New("app did not become reachable through localtest")
	errDotnetTargetPathEmpty           = errors.New("dotnet TargetPath is empty")
	errStudioctlConfigRequired         = errors.New("studioctl config is required")
)

// RunCommand implements `studioctl run` and `studioctl app run`.
type RunCommand struct {
	out             *ui.Output
	cfg             *config.Config
	service         *appsvc.Service
	containerClient containerclient.Connect
}

// NewRunCommand creates a new top-level run alias command.
func NewRunCommand(cfg *config.Config, out *ui.Output, containerClient containerclient.Connect) *RunCommand {
	return newRunCommand(cfg, out, appsvc.NewService(cfg), containerClient)
}

func newRunCommand(
	cfg *config.Config,
	out *ui.Output,
	service *appsvc.Service,
	containerClient containerclient.Connect,
) *RunCommand {
	return &RunCommand{
		out:             out,
		cfg:             cfg,
		service:         service,
		containerClient: containerClient,
	}
}

// Usage returns the top-level run command usage.
func (c *RunCommand) Usage() string {
	return c.UsageFor("run")
}

// Name returns the command name.
func (c *RunCommand) Name() string { return "run" }

// Synopsis returns a short description.
func (c *RunCommand) Synopsis() string { return "Run app (alias for 'app run')" }

// UsageFor returns usage text for the supplied command path.
func (c *RunCommand) UsageFor(commandPath string) string {
	return joinLines(
		fmt.Sprintf("Usage: %s %s [-p PATH] [-- app args]", osutil.CurrentBin(), commandPath),
		"",
		"Builds and runs the Altinn app. The app is auto-detected from the",
		"current directory, or can be specified with -p.",
		"",
		"The app is ready once Localtest routes to it. Start Localtest first with",
		fmt.Sprintf("'%s env up': without it, run stops the app and fails.", osutil.CurrentBin()),
		"",
		"Arguments after -- are passed directly to the app.",
		"",
		"Options:",
		"  -p, --path PATH       Specify app directory (overrides auto-detect)",
		"  -m, --mode MODE       Run mode: process or container (default: process)",
		"  -d, --detach          Run app in background",
		"  --random-host-port    Use a random host port (default: true)",
		"  --dev-frontend        Use frontend dev server assets",
		"  --image-tag IMAGE     Use a specific app container image tag (container mode)",
		"  --pull                Pull app container image before start (container mode)",
		"  --skip-build          Skip building the app before start",
		runtimeVersionUsage,
		"  --startup-timeout DURATION",
		fmt.Sprintf("                       Wait duration for app startup (default %s)", defaultAppStartupTimeout),
		"  --json                Output as JSON (requires --detach)",
		"  -h, --help            Show this help",
	)
}

type runFlags struct {
	appPath        string
	mode           string
	imageTag       string
	startupTimeout time.Duration
	detach         bool
	pullImage      bool
	randomHostPort bool
	devFrontend    bool
	skipBuild      bool
	jsonOutput     bool
	// runtimeVersion is the runtime version of the app's libraries that the developer names, or zero.
	runtimeVersion runtimeVersionFlag
}

type runDetachedOutput struct {
	AppID       string `json:"appId"`
	Mode        string `json:"mode"`
	URL         string `json:"url"`
	LogPath     string `json:"logPath,omitempty"`
	ContainerID string `json:"containerId,omitempty"`
	Name        string `json:"name,omitempty"`
	ProcessID   int    `json:"processId,omitempty"`
	HostPort    int    `json:"hostPort,omitempty"`
	JSONOutput  bool   `json:"-"`
}

type containerRunProgress struct {
	renderer    resourcegraph.Renderer
	imageID     resource.ResourceID
	containerID resource.ResourceID
}

type appRunDetail struct {
	label string
	value string
}

func (o runDetachedOutput) Print(out *ui.Output) error {
	if o.JSONOutput {
		return printJSONOutput(out, "run", o)
	}
	return nil
}

// Run executes the top-level run alias.
func (c *RunCommand) Run(ctx context.Context, args []string) error {
	return c.RunWithCommandPath(ctx, args, "run")
}

// RunWithCommandPath executes run with usage text bound to commandPath.
func (c *RunCommand) RunWithCommandPath(ctx context.Context, args []string, commandPath string) error {
	flags, dotnetArgs, help, err := c.parseRunFlags(args, commandPath)
	if err != nil {
		return err
	}
	if help {
		c.out.Print(c.UsageFor(commandPath))
		return nil
	}

	target, err := c.service.ResolveRunTarget(ctx, flags.appPath)
	if err != nil {
		if errors.Is(err, repocontext.ErrAppNotFound) {
			return fmt.Errorf("%w: run from an app directory or use -p to specify path", ErrNoAppFound)
		}
		return fmt.Errorf("resolve app: %w", err)
	}

	if err := c.printResolvedRunTarget(target); err != nil {
		return err
	}
	c.deleteExpiredAppLogs()

	runErr := c.runTarget(ctx, target, dotnetArgs, flags)
	if errors.Is(runErr, errAppRunStopped) {
		c.printAppStopped()
		return nil
	}
	return runErr
}

func (c *RunCommand) parseRunFlags(args []string, commandPath string) (runFlags, []string, bool, error) {
	fs := flag.NewFlagSet(commandPath, flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	var flags runFlags
	fs.StringVar(&flags.appPath, "p", "", "App directory path")
	fs.StringVar(&flags.appPath, "path", "", "App directory path")
	fs.StringVar(&flags.mode, "m", runModeProcess, "Run mode")
	fs.StringVar(&flags.mode, "mode", runModeProcess, "Run mode")
	fs.StringVar(&flags.imageTag, "image-tag", "", "App container image tag")
	fs.BoolVar(&flags.detach, "d", false, "Run app in background")
	fs.BoolVar(&flags.detach, "detach", false, "Run app in background")
	fs.BoolVar(&flags.pullImage, "pull", false, "Pull app container image before start")
	fs.BoolVar(&flags.randomHostPort, "random-host-port", true, "Use a random host port")
	fs.BoolVar(&flags.devFrontend, "dev-frontend", false, "Use frontend dev server assets")
	fs.BoolVar(&flags.skipBuild, "skip-build", false, "Skip building the app before start")
	fs.DurationVar(&flags.startupTimeout, "startup-timeout", defaultAppStartupTimeout, "Wait duration for app startup")
	fs.BoolVar(&flags.jsonOutput, "json", false, "Output as JSON")
	fs.Var(&flags.runtimeVersion, "runtime-version", "Runtime version of the app's libraries")

	var cmdArgs, dotnetArgs []string
	for i, arg := range args {
		if arg == "--" {
			cmdArgs = args[:i]
			dotnetArgs = args[i+1:]
			break
		}
	}
	if len(cmdArgs) == 0 && len(dotnetArgs) == 0 {
		cmdArgs = args
	}

	if err := fs.Parse(cmdArgs); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return flags, nil, true, nil
		}
		return flags, nil, false, fmt.Errorf("parsing flags: %w", err)
	}
	if err := validateRunFlags(flags); err != nil {
		return flags, nil, false, err
	}
	return flags, dotnetArgs, false, nil
}

// runtimeVersionUsage is the help line of --runtime-version, which app run and app env share.
const runtimeVersionUsage = "  --runtime-version N   Run on runtime version N, for an app whose files don't show its library version"

// runtimeVersionFlag is --runtime-version: the runtime version of the app's libraries that the developer names, for
// an app whose files don't show it, or zero when they name none. studioctl-server decides the setup with it.
type runtimeVersionFlag int

// errRuntimeVersionNotANumber is a --runtime-version that names no runtime version. The flag package words the rest.
var errRuntimeVersionNotANumber = errors.New("must be a positive whole number, such as 9")

func (v *runtimeVersionFlag) String() string {
	if v == nil || *v == 0 {
		return ""
	}
	return strconv.Itoa(int(*v))
}

func (v *runtimeVersionFlag) Set(value string) error {
	number, err := strconv.Atoi(value)
	if err != nil || number < 1 {
		return errRuntimeVersionNotANumber
	}
	*v = runtimeVersionFlag(number)
	return nil
}

func validateRunFlags(flags runFlags) error {
	if flags.mode != runModeProcess && flags.mode != runModeContainer {
		return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.mode)
	}
	if flags.jsonOutput && !flags.detach {
		return fmt.Errorf("%w: --json requires --detach", ErrInvalidFlagValue)
	}
	if flags.startupTimeout < time.Second {
		return fmt.Errorf("%w: --startup-timeout must be at least 1s", ErrInvalidFlagValue)
	}
	return nil
}

func (c *RunCommand) printResolvedRunTarget(target appsvc.RunTarget) error {
	cwd, err := os.Getwd()
	if err != nil {
		return fmt.Errorf("get working directory: %w", err)
	}
	if target.Detection.AppRoot != cwd {
		c.out.Verbosef("Using app at %s (detected via %s)", target.Detection.AppRoot, target.Detection.AppDetectedFrom)
	}
	return nil
}

func (c *RunCommand) printAppReady(appID, baseURL string, details ...appRunDetail) {
	printRunStatusf(c.out, "%s %s", runStatusLabel("App ready:", ui.ColorGreen), baseURL)
	details = append(details, c.maskinportenRunDetail(appID))
	for _, detail := range details {
		if detail.value == "" {
			continue
		}
		printRunStatusf(c.out, "  - %s %s", runStatusLabel(detail.label+":", ui.ColorGray), detail.value)
	}
	printRunStatusf(c.out, "%s %s", runStatusLabel("Logs:", ui.ColorBlue), "studioctl app logs")
}

// maskinportenRunDetail names the Maskinporten client studioctl provisions to the run, when one is stored.
// Nothing is printed otherwise: most local runs never mint a Maskinporten token.
func (c *RunCommand) maskinportenRunDetail(appID string) appRunDetail {
	detail := appRunDetail{label: "Maskinporten", value: ""}
	if c.cfg == nil || c.cfg.Home == "" {
		return detail
	}
	dir, err := c.cfg.AppSecretsDir(appID)
	if err != nil {
		return detail
	}
	client, err := appsecrets.LoadMaskinportenClient(dir)
	if err != nil {
		return detail
	}
	detail.value = client.ClientID + " (" + appsecrets.Environment(client.Authority) + ")"
	return detail
}

func (c *RunCommand) printAppStopped() {
	printRunStatusf(c.out, "%s", runStatusLabel("App stopped.", ui.ColorGray))
}

func appRunDisplayURL(topology envtopology.Local, appID string) string {
	baseURL := topology.AppBaseURL()
	org, app, ok := strings.Cut(appID, "/")
	if !ok {
		return baseURL
	}
	return strings.NewReplacer(
		"{org}", org,
		"{app}", app,
		"{Org}", org,
		"{App}", app,
	).Replace(baseURL)
}

func appRunOutputURL(registrationURL string, displayURL string, jsonOutput bool) string {
	if jsonOutput {
		return registrationURL
	}
	return displayURL
}

func processRunDetails(processID int) []appRunDetail {
	details := []appRunDetail{{label: "Mode", value: runModeProcess}}
	if processID > 0 {
		details = append(details, appRunDetail{label: "PID", value: strconv.Itoa(processID)})
	}
	return details
}

func containerRunDetails(name string) []appRunDetail {
	details := []appRunDetail{{label: "Mode", value: runModeContainer}}
	if name != "" {
		details = append(details, appRunDetail{label: "Name", value: name})
	}
	return details
}

func printRunStatusf(out *ui.Output, format string, args ...any) {
	out.Println(runStatusPrefix() + fmt.Sprintf(format, args...))
}

func runStatusPrefix() string {
	prefix := "studioctl"
	if ui.Colors() {
		prefix = ui.ColorStyle(ui.ColorCyan).Render(prefix)
	}
	return prefix + "  "
}

func runStatusLabel(label string, color ui.Color) string {
	if !ui.Colors() {
		return label
	}
	return ui.ColorStyle(color).Render(label)
}

func (c *RunCommand) runTarget(
	ctx context.Context,
	target appsvc.RunTarget,
	dotnetArgs []string,
	flags runFlags,
) error {
	topology, err := envlocaltest.RecordedTopology(c.cfg)
	if err != nil {
		return fmt.Errorf("read localtest port: %w", err)
	}
	switch flags.mode {
	case runModeProcess:
		return c.runDotnet(ctx, target, dotnetArgs, topology, flags)
	case runModeContainer:
		return c.runDocker(ctx, target, dotnetArgs, topology, flags)
	default:
		return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.mode)
	}
}

// localRun is what a local run of the app gets, which a refused app does not get.
func (c *RunCommand) localRun(ctx context.Context, appRoot string, flags runFlags) (appsvc.LocalRun, error) {
	if c.cfg == nil {
		return appsvc.LocalRun{}, errStudioctlConfigRequired
	}
	if err := newStudioctlServerAccess(c.cfg).ensure(ctx); err != nil {
		return appsvc.LocalRun{}, startStudioctlServerError(err)
	}
	run, err := appsvc.ResolveLocalRun(
		ctx,
		c.out,
		studioctlserver.NewClient(c.cfg),
		appRoot,
		int(flags.runtimeVersion),
	)
	if err != nil {
		return appsvc.LocalRun{}, err //nolint:wrapcheck // ResolveLocalRun says what is wrong, for the developer.
	}
	c.out.Verbosef("Running the app with %s", run.Setup)
	return run, nil
}

func runAppFrontendAssetBaseUrl(topology envtopology.Local, flags runFlags) string {
	if !flags.devFrontend {
		return ""
	}
	return topology.PublicBaseURL(envtopology.ComponentFrontendDevServer)
}

// collectorEndpoint is the environment's OpenTelemetry collector while it runs, and empty otherwise: an app without
// one exports nothing.
func (c *RunCommand) collectorEndpoint(ctx context.Context, topology envtopology.Local) string {
	endpoint, err := envlocaltest.DetectCollectorEndpoint(ctx, c.containerClient, topology)
	if err != nil {
		c.out.Verbosef("no OpenTelemetry collector: %v", err)
	}
	return endpoint
}

func (c *RunCommand) runDotnet(
	ctx context.Context,
	target appsvc.RunTarget,
	args []string,
	topology envtopology.Local,
	flags runFlags,
) error {
	appPath := target.Detection.AppRoot
	run, setupErr := c.localRun(ctx, appPath, flags)
	if setupErr != nil {
		return setupErr
	}
	setup := run.Setup
	spec, specErr := c.service.BuildDotnetRunSpec(
		ctx,
		appPath,
		args,
		os.Environ(),
		topology,
		appsvc.DotnetRunOptions{
			OTLPEndpoint:            c.collectorEndpoint(ctx, topology),
			RandomHostPort:          flags.randomHostPort,
			AppFrontendAssetBaseUrl: runAppFrontendAssetBaseUrl(topology, flags),
			Setup:                   setup,
		},
	)
	if specErr != nil {
		return fmt.Errorf("build process run spec: %w", specErr)
	}

	if err := c.buildDotnetAppIfNeeded(ctx, spec, flags); err != nil {
		return err
	}

	cmd, waitErr, processName, logPath, cleanupLog, err := c.startDotnetRun(ctx, target, spec, flags)
	if err != nil {
		return err
	}
	defer cleanupLog()

	baseURL, err := c.registerStartedDotnetApp(ctx, target, spec, cmd, waitErr, topology, flags)
	if err != nil {
		return err
	}
	if flags.detach {
		return runDetachedOutput{
			AppID:       target.AppID,
			Mode:        runModeProcess,
			URL:         appRunOutputURL(baseURL, appRunDisplayURL(topology, target.AppID), flags.jsonOutput),
			LogPath:     logPath,
			ContainerID: "",
			Name:        processName,
			ProcessID:   cmd.Process.Pid,
			HostPort:    0,
			JSONOutput:  flags.jsonOutput,
		}.Print(c.out)
	}
	defer c.unregisterAppBestEffort(ctx, target.AppID)

	select {
	case err := <-waitErr:
		if err != nil {
			if ctx.Err() != nil {
				return errAppRunStopped
			}
			return fmt.Errorf("running dotnet: %w", err)
		}
		if ctx.Err() != nil {
			return errAppRunStopped
		}
		return nil
	case <-ctx.Done():
		stopDotnetProcess(cmd.Process, waitErr)
		return errAppRunStopped
	}
}

func (c *RunCommand) startDotnetRun(
	ctx context.Context,
	target appsvc.RunTarget,
	spec appsvc.DotnetRunSpec,
	flags runFlags,
) (*exec.Cmd, chan error, string, string, func(), error) {
	targetPath, err := c.resolveDotnetTargetPath(ctx, spec)
	if err != nil {
		return nil, nil, "", "", nil, err
	}
	command, commandArgs := appsvc.DotnetAppRunCommand(targetPath, spec.AppArgs)
	c.out.Verbosef("Running: %s %v", command, commandArgs)

	cmd := processutil.CommandContext(context.WithoutCancel(ctx), command, commandArgs...)
	logPath, cleanupLog, err := c.configureDotnetRunCommand(cmd, target, spec, flags)
	if err != nil {
		return nil, nil, "", "", nil, err
	}

	if err := cmd.Start(); err != nil {
		cleanupLog()
		return nil, nil, "", "", nil, fmt.Errorf("start dotnet: %w", err)
	}

	waitErr := waitForCommand(cmd)
	processName := filepath.Base(targetPath)
	if err := c.writeProcessLogMetadata(target.AppID, cmd.Process.Pid, processName, logPath); err != nil {
		stopDotnetProcess(cmd.Process, waitErr)
		cleanupLog()
		return nil, nil, "", "", nil, err
	}

	return cmd, waitErr, processName, logPath, cleanupLog, nil
}

func (c *RunCommand) configureDotnetRunCommand(
	cmd *exec.Cmd,
	target appsvc.RunTarget,
	spec appsvc.DotnetRunSpec,
	flags runFlags,
) (string, func(), error) {
	cmd.Dir = spec.Dir
	cmd.Env = dotnetRunCommandEnv(spec.Env, flags, ui.Colors() && c.out.IsTerminal())
	logFile, logPath, err := c.openAppLog(target.AppID)
	if err != nil {
		return "", nil, err
	}
	if !flags.detach {
		cmd.Stdin = os.Stdin
		cmd.Stdout = io.MultiWriter(os.Stdout, logFile)
		cmd.Stderr = io.MultiWriter(os.Stderr, logFile)
		return logPath, func() { closeAppLog(c.out, logFile) }, nil
	}

	cmd.Stdout = logFile
	cmd.Stderr = logFile
	osutil.ApplyDetachedAttrs(cmd)
	return logPath, func() { closeAppLog(c.out, logFile) }, nil
}

func waitForCommand(cmd *exec.Cmd) chan error {
	waitErr := make(chan error, 1)
	go func() {
		waitErr <- cmd.Wait()
	}()
	return waitErr
}

func (c *RunCommand) registerStartedDotnetApp(
	ctx context.Context,
	target appsvc.RunTarget,
	spec appsvc.DotnetRunSpec,
	cmd *exec.Cmd,
	waitErr chan error,
	topology envtopology.Local,
	flags runFlags,
) (string, error) {
	monitor := processReadinessMonitor(waitErr)
	runInfo := nativeAppRunInfo(cmd.Process.Pid)
	return c.registerStartedDotnetAppWithRunInfo(ctx, target, spec, cmd, waitErr, topology, monitor, runInfo, flags)
}

func (c *RunCommand) registerStartedDotnetAppWithRunInfo(
	ctx context.Context,
	target appsvc.RunTarget,
	spec appsvc.DotnetRunSpec,
	cmd *exec.Cmd,
	waitErr chan error,
	topology envtopology.Local,
	monitor readinessMonitor,
	runInfo studioctlserver.AppRegistration,
	flags runFlags,
) (string, error) {
	var baseURL string
	var registerErr error
	if flags.randomHostPort {
		baseURL, registerErr = c.registerProcessAndWaitForApp(
			ctx,
			target.AppID,
			cmd.Process.Pid,
			topology,
			runInfo,
			monitor,
			flags.startupTimeout,
			flags.jsonOutput,
		)
	} else {
		baseURL, registerErr = c.registerPortAndWaitForApp(
			ctx,
			target.AppID,
			spec.Port,
			topology,
			runInfo,
			monitor,
			flags.startupTimeout,
			flags.jsonOutput,
		)
	}
	if registerErr != nil {
		stopDotnetProcess(cmd.Process, waitErr)
		return "", registerErr
	}
	return baseURL, nil
}

func (c *RunCommand) buildDotnetApp(ctx context.Context, spec appsvc.DotnetRunSpec, quiet bool) error {
	c.out.Verbosef("Running: dotnet %v", spec.BuildArgs)
	cmd := processutil.CommandContext(ctx, "dotnet", spec.BuildArgs...)
	cmd.Dir = spec.Dir
	var stderr bytes.Buffer
	if quiet {
		cmd.Stdout = io.Discard
		cmd.Stderr = &stderr
	} else {
		cmd.Stdout = os.Stdout
		cmd.Stderr = os.Stderr
	}
	if err := cmd.Run(); err != nil {
		if quiet {
			stderrText := strings.TrimSpace(stderr.String())
			if stderrText != "" {
				return fmt.Errorf("build dotnet app: %w: %s", err, stderrText)
			}
		}
		return fmt.Errorf("build dotnet app: %w", err)
	}
	return nil
}

func (c *RunCommand) buildDotnetAppIfNeeded(ctx context.Context, spec appsvc.DotnetRunSpec, flags runFlags) error {
	if flags.skipBuild {
		return nil
	}
	return c.buildDotnetApp(ctx, spec, flags.jsonOutput)
}

func (c *RunCommand) resolveDotnetTargetPath(ctx context.Context, spec appsvc.DotnetRunSpec) (string, error) {
	c.out.Verbosef("Running: dotnet %v", spec.TargetPathArgs)
	cmd := processutil.CommandContext(ctx, "dotnet", spec.TargetPathArgs...)
	cmd.Dir = spec.Dir
	var stderr bytes.Buffer
	cmd.Stderr = &stderr
	output, err := cmd.Output()
	if err != nil {
		return "", fmt.Errorf("resolve dotnet target path: %w: %s", err, strings.TrimSpace(stderr.String()))
	}

	targetPath := lastNonEmptyLine(output)
	if targetPath == "" {
		return "", errDotnetTargetPathEmpty
	}
	if !filepath.IsAbs(targetPath) {
		targetPath = filepath.Join(filepath.Dir(spec.ProjectPath), targetPath)
	}
	if _, err := os.Stat(targetPath); err != nil {
		return "", fmt.Errorf("stat dotnet target path: %w", err)
	}
	return targetPath, nil
}

func lastNonEmptyLine(output []byte) string {
	lines := bytes.Split(output, []byte{'\n'})
	for _, rawLine := range slices.Backward(lines) {
		line := strings.TrimSpace(string(rawLine))
		if line != "" {
			return line
		}
	}
	return ""
}

const dotnetAnsiColorRedirectionEnv = "DOTNET_SYSTEM_CONSOLE_ALLOW_ANSI_COLOR_REDIRECTION"

func dotnetRunCommandEnv(env []string, flags runFlags, colors bool) []string {
	if flags.detach || !colors {
		return env
	}
	return envWithDefault(env, dotnetAnsiColorRedirectionEnv, "1")
}

func envWithDefault(env []string, key string, value string) []string {
	prefix := key + "="
	for _, entry := range env {
		if strings.HasPrefix(entry, prefix) {
			return env
		}
	}

	result := make([]string, 0, len(env)+1)
	result = append(result, env...)
	result = append(result, prefix+value)
	return result
}

func (c *RunCommand) openAppLog(appID string) (*os.File, string, error) {
	if c.cfg == nil {
		return nil, "", errStudioctlConfigRequired
	}
	logDir := c.cfg.AppLogDir(appsupport.SanitizeAppID(appID))
	lastErr := errAppLogCreateCollision
	for range maxAppLogCreateAttempts {
		// Create the directory on each attempt: another run's log retention removes empty app log directories.
		if err := os.MkdirAll(logDir, osutil.DirPermOwnerOnly); err != nil {
			return nil, "", fmt.Errorf("create app log directory: %w", err)
		}
		logPath, err := appsupport.NextLogPath(logDir, time.Now().UTC())
		if err != nil {
			lastErr = fmt.Errorf("resolve app log path: %w", err)
			if errors.Is(err, os.ErrNotExist) {
				continue
			}
			return nil, "", lastErr
		}
		//nolint:gosec // G304: log path stays under the configured studioctl log directory; app ID is path-sanitized.
		logFile, err := os.OpenFile(logPath, os.O_CREATE|os.O_EXCL|os.O_WRONLY, osutil.FilePermOwnerOnly)
		switch {
		case errors.Is(err, os.ErrExist):
			lastErr = errAppLogCreateCollision
			continue
		case err != nil:
			lastErr = fmt.Errorf("open app log: %w", err)
			if errors.Is(err, os.ErrNotExist) {
				continue
			}
			return nil, "", lastErr
		}
		return logFile, logPath, nil
	}

	return nil, "", fmt.Errorf("create app log: %w", lastErr)
}

// deleteExpiredAppLogs deletes old app run logs before this run creates its own,
// so a run never deletes the log it writes to. Failure does not stop the run.
func (c *RunCommand) deleteExpiredAppLogs() {
	if c.cfg == nil {
		return
	}
	if err := appsupport.DeleteExpiredLogs(c.cfg.AppLogsDir(), time.Now()); err != nil {
		c.out.Verbosef("failed to delete expired app logs: %v", err)
	}
}

func closeAppLog(out *ui.Output, logFile *os.File) {
	if err := logFile.Close(); err != nil {
		out.Verbosef("failed to close app log: %v", err)
	}
}

func (c *RunCommand) writeProcessLogMetadata(appID string, processID int, processName string, logPath string) error {
	if err := appsupport.WriteRunMetadata(logPath, appsupport.RunMetadata{
		StartedAt: time.Now().UTC(),
		AppID:     appID,
		Mode:      runModeProcess,
		ID:        strconv.Itoa(processID),
		Name:      processName,
		LogPath:   logPath,
		ProcessID: processID,
		HostPort:  0,
	}); err != nil {
		return fmt.Errorf("write app log metadata: %w", err)
	}
	return nil
}

func nativeAppRunInfo(processID int) studioctlserver.AppRegistration {
	return studioctlserver.AppRegistration{
		AppID:          "",
		ContainerID:    "",
		HostPort:       0,
		ProcessID:      processID,
		TimeoutSeconds: 0,
	}
}

//nolint:errcheck // The process is being stopped, so its exit error is expected and not reported.
func stopDotnetProcess(process *os.Process, waitErr <-chan error) {
	signalProcessBestEffort(process, os.Interrupt)
	select {
	case <-waitErr:
	case <-time.After(dotnetShutdownTimeout):
		killProcessBestEffort(process)
		<-waitErr
	}
}

//nolint:errcheck,gosec // Shutdown signaling is best-effort; timeout fallback kills the process.
func signalProcessBestEffort(process *os.Process, signal os.Signal) {
	if process == nil {
		return
	}
	process.Signal(signal)
}

//nolint:errcheck,gosec // Cleanup fallback is best-effort after graceful shutdown times out.
func killProcessBestEffort(process *os.Process) {
	if process == nil {
		return
	}
	process.Kill()
}

type readinessMonitor func(context.Context) error

func processReadinessMonitor(waitErr chan error) readinessMonitor {
	return func(context.Context) error {
		select {
		case err := <-waitErr:
			waitErr <- err
			if err != nil {
				return fmt.Errorf("%w: %w", errAppExitedBeforeReady, err)
			}
			return errAppExitedBeforeReady
		default:
			return nil
		}
	}
}

func containerReadinessMonitor(
	client containerruntime.ContainerClient,
	containerID string,
) readinessMonitor {
	return func(ctx context.Context) error {
		state, err := client.ContainerState(ctx, containerID)
		if err != nil {
			return fmt.Errorf("inspect app container state while waiting for startup: %w", err)
		}
		if !state.Running {
			if state.Status != "" {
				return fmt.Errorf("%w: %s", errAppContainerStoppedBeforeReady, state.Status)
			}
			return errAppContainerStoppedBeforeReady
		}
		return nil
	}
}

func (c *RunCommand) registerPortAndWaitForApp(
	ctx context.Context,
	appID string,
	port int,
	topology envtopology.Local,
	runInfo studioctlserver.AppRegistration,
	monitor readinessMonitor,
	startupTimeout time.Duration,
	jsonOutput bool,
) (string, error) {
	if c.cfg == nil {
		return "", errStudioctlConfigRequired
	}
	if err := studioctlserver.EnsureStarted(ctx, c.cfg, topology.IngressPort()); err != nil {
		return "", startupOperationError(ctx, "start studioctl-server", err)
	}

	client := studioctlserver.NewClient(c.cfg)
	baseURL, err := registerPortAppWithStartupMonitor(ctx, client, appID, port, runInfo, monitor, startupTimeout)
	if err != nil {
		return "", err
	}

	if !jsonOutput {
		c.printAppReady(appID, appRunDisplayURL(topology, appID), processRunDetails(runInfo.ProcessID)...)
	}
	return baseURL, nil
}

func registerPortAppWithStartupMonitor(
	ctx context.Context,
	client *studioctlserver.Client,
	appID string,
	port int,
	runInfo studioctlserver.AppRegistration,
	monitor readinessMonitor,
	startupTimeout time.Duration,
) (string, error) {
	registration := studioctlserver.AppRegistration{
		AppID:          appID,
		ContainerID:    "",
		HostPort:       port,
		ProcessID:      0,
		TimeoutSeconds: int(startupTimeout.Seconds()),
	}
	applyAppRunInfo(&registration, runInfo)
	return registerAppWithStartupMonitor(
		ctx,
		client,
		registration,
		monitor,
		startupTimeout,
		portAppRegistrationTimeoutError(appID, port, startupTimeout),
	)
}

func portAppRegistrationTimeoutError(appID string, port int, startupTimeout time.Duration) error {
	return fmt.Errorf(
		"%w: app %s did not become reachable through Localtest on port %d within %s",
		errAppStartupTimedOut,
		appID,
		port,
		startupTimeout,
	)
}

func (c *RunCommand) registerContainerAndWaitForApp(
	ctx context.Context,
	appID string,
	hostPort int,
	containerName string,
	topology envtopology.Local,
	runInfo studioctlserver.AppRegistration,
	monitor readinessMonitor,
	startupTimeout time.Duration,
	jsonOutput bool,
) (string, error) {
	if c.cfg == nil {
		return "", errStudioctlConfigRequired
	}
	if err := studioctlserver.EnsureStarted(ctx, c.cfg, topology.IngressPort()); err != nil {
		return "", startupOperationError(ctx, "start studioctl-server", err)
	}

	client := studioctlserver.NewClient(c.cfg)
	baseURL, err := registerPortAppWithStartupMonitor(ctx, client, appID, hostPort, runInfo, monitor, startupTimeout)
	if err != nil {
		return "", err
	}

	if !jsonOutput {
		c.printAppReady(appID, appRunDisplayURL(topology, appID), containerRunDetails(containerName)...)
	}
	return baseURL, nil
}

func (c *RunCommand) registerProcessAndWaitForApp(
	ctx context.Context,
	appID string,
	processID int,
	topology envtopology.Local,
	runInfo studioctlserver.AppRegistration,
	monitor readinessMonitor,
	startupTimeout time.Duration,
	jsonOutput bool,
) (string, error) {
	if c.cfg == nil {
		return "", errStudioctlConfigRequired
	}
	if err := studioctlserver.EnsureStarted(ctx, c.cfg, topology.IngressPort()); err != nil {
		return "", startupOperationError(ctx, "start studioctl-server", err)
	}

	client := studioctlserver.NewClient(c.cfg)
	baseURL, err := registerProcessAppWithStartupMonitor(
		ctx,
		client,
		appID,
		processID,
		runInfo,
		monitor,
		startupTimeout,
	)
	if err != nil {
		return "", err
	}

	if !jsonOutput {
		c.printAppReady(appID, appRunDisplayURL(topology, appID), processRunDetails(processID)...)
	}
	return baseURL, nil
}

func registerProcessAppWithStartupMonitor(
	ctx context.Context,
	client appStartupClient,
	appID string,
	processID int,
	runInfo studioctlserver.AppRegistration,
	monitor readinessMonitor,
	startupTimeout time.Duration,
) (string, error) {
	registration := studioctlserver.AppRegistration{
		AppID:          appID,
		ContainerID:    "",
		HostPort:       0,
		ProcessID:      processID,
		TimeoutSeconds: int(startupTimeout.Seconds()),
	}
	applyAppRunInfo(&registration, runInfo)
	return registerAppWithStartupMonitor(
		ctx,
		client,
		registration,
		monitor,
		startupTimeout,
		processAppRegistrationTimeoutError(appID, processID, startupTimeout),
	)
}

func applyAppRunInfo(registration *studioctlserver.AppRegistration, runInfo studioctlserver.AppRegistration) {
	if runInfo.ProcessID > 0 {
		registration.ProcessID = runInfo.ProcessID
	}
	registration.ContainerID = runInfo.ContainerID
	if runInfo.HostPort > 0 {
		registration.HostPort = runInfo.HostPort
	}
}

func registerAppWithStartupMonitor(
	ctx context.Context,
	client appStartupClient,
	registration studioctlserver.AppRegistration,
	monitor readinessMonitor,
	startupTimeout time.Duration,
	timeoutErr error,
) (string, error) {
	waitCtx, cancel := context.WithTimeout(ctx, startupTimeout)
	defer cancel()

	if err := monitor(waitCtx); err != nil {
		return "", startupMonitorError(ctx, waitCtx, client, registration, err, timeoutErr)
	}

	registrationDone := make(chan appRegistrationResult, 1)
	go func() {
		baseURL, err := client.RegisterApp(waitCtx, registration)
		registrationDone <- appRegistrationResult{baseURL: baseURL, err: err}
	}()

	ticker := time.NewTicker(appStartupPollInterval)
	defer ticker.Stop()

	for {
		if ctx.Err() != nil {
			return "", errAppRunStopped
		}
		if waitCtx.Err() != nil {
			return "", appStartupTimeoutError(ctx, client, registration, timeoutErr)
		}

		select {
		case result := <-registrationDone:
			return resolveAppRegistrationResult(ctx, waitCtx, client, registration, result, timeoutErr)
		case <-ticker.C:
			if err := monitor(waitCtx); err != nil {
				return "", startupMonitorError(ctx, waitCtx, client, registration, err, timeoutErr)
			}
		case <-ctx.Done():
			return "", errAppRunStopped
		case <-waitCtx.Done():
			return "", appStartupTimeoutError(ctx, client, registration, timeoutErr)
		}
	}
}

type appRegistrationResult struct {
	err     error
	baseURL string
}

func resolveAppRegistrationResult(
	ctx context.Context,
	waitCtx context.Context,
	client appStartupClient,
	registration studioctlserver.AppRegistration,
	result appRegistrationResult,
	timeoutErr error,
) (string, error) {
	if result.err == nil {
		return result.baseURL, nil
	}
	if errors.Is(result.err, studioctlserver.ErrLocaltestUnavailable) {
		if ctx.Err() != nil {
			return "", errAppRunStopped
		}
		return "", fmt.Errorf("%w: run '%s env up'", studioctlserver.ErrLocaltestUnavailable, osutil.CurrentBin())
	}
	if errors.Is(result.err, studioctlserver.ErrAppEndpointNotFound) ||
		errors.Is(result.err, context.DeadlineExceeded) ||
		waitCtx.Err() != nil {
		return "", appStartupTimeoutError(ctx, client, registration, timeoutErr)
	}
	if ctx.Err() != nil {
		return "", errAppRunStopped
	}
	return "", startupOperationError(ctx, "register app with studioctl-server", result.err)
}

func startupMonitorError(
	ctx context.Context,
	waitCtx context.Context,
	client appStartupClient,
	registration studioctlserver.AppRegistration,
	err error,
	timeoutErr error,
) error {
	if ctx.Err() != nil {
		return errAppRunStopped
	}
	if waitCtx.Err() != nil {
		return appStartupTimeoutError(ctx, client, registration, timeoutErr)
	}
	return err
}

type appStartupClient interface {
	RegisterApp(ctx context.Context, registration studioctlserver.AppRegistration) (string, error)
	Status(ctx context.Context) (*studioctlserver.Status, error)
}

func appStartupTimeoutError(
	ctx context.Context,
	client appStartupClient,
	registration studioctlserver.AppRegistration,
	timeoutErr error,
) error {
	if ctx.Err() != nil {
		return errAppRunStopped
	}
	status, err := client.Status(ctx)
	if ctx.Err() != nil {
		return errAppRunStopped
	}
	if err != nil {
		return fmt.Errorf("%w: could not inspect studioctl-server status: %w", timeoutErr, err)
	}
	return appStartupTimeoutErrorFromStatus(registration, status, timeoutErr)
}

func appStartupTimeoutErrorFromStatus(
	registration studioctlserver.AppRegistration,
	status *studioctlserver.Status,
	timeoutErr error,
) error {
	for _, app := range status.Apps {
		if !appMatchesRegistration(app, registration) {
			continue
		}
		return fmt.Errorf(
			"%w: endpoint %s was discovered, but Localtest Storage did not return metadata for %s",
			timeoutErr,
			app.BaseURL,
			registration.AppID,
		)
	}
	return fmt.Errorf("%w: no matching app metadata endpoint was discovered", timeoutErr)
}

func appMatchesRegistration(
	app studioctlserver.DiscoveredApp,
	registration studioctlserver.AppRegistration,
) bool {
	if !strings.EqualFold(app.AppID, registration.AppID) {
		return false
	}
	if registration.ProcessID > 0 && (app.ProcessID == nil || *app.ProcessID != registration.ProcessID) {
		return false
	}
	if registration.ContainerID != "" && app.ContainerID != registration.ContainerID {
		return false
	}
	return registration.HostPort <= 0 || (app.HostPort != nil && *app.HostPort == registration.HostPort)
}

func processAppRegistrationTimeoutError(appID string, processID int, startupTimeout time.Duration) error {
	return fmt.Errorf(
		"%w: app %s did not become reachable through Localtest from process %d within %s",
		errAppStartupTimedOut,
		appID,
		processID,
		startupTimeout,
	)
}

func startupOperationError(ctx context.Context, operation string, err error) error {
	if ctx.Err() != nil {
		return errAppRunStopped
	}
	return fmt.Errorf("%s: %w", operation, err)
}

func (c *RunCommand) unregisterAppBestEffort(ctx context.Context, appID string) {
	if c.cfg == nil {
		return
	}

	cleanupCtx, cancel := context.WithTimeout(context.WithoutCancel(ctx), studioctlServerCleanupTimeout)
	defer cancel()

	if err := studioctlserver.NewClient(c.cfg).UnregisterApp(cleanupCtx, appID); err != nil {
		c.out.Verbosef("failed to unregister app %s from studioctl-server: %v", appID, err)
	}
}

func (c *RunCommand) startContainerRunProgress(spec appsvc.DockerRunSpec, flags runFlags) *containerRunProgress {
	progress := newContainerRunProgress(spec, flags)
	if flags.jsonOutput {
		return progress
	}

	verbose := false
	if c.cfg != nil {
		verbose = c.cfg.Verbose
	}

	resources := containerRunProgressResources(spec, flags)
	switch resourcegraph.DetectMode(c.out, verbose) {
	case resourcegraph.ModeTable:
		progress.renderer = resourcegraph.NewTable(c.out, resources, resourcegraph.OperationApply)
	case resourcegraph.ModeCompact:
		progress.renderer = resourcegraph.NewCompact(c.out, resources, resourcegraph.OperationApply)
	case resourcegraph.ModeLog:
		progress.renderer = resourcegraph.NewLog(
			c.out,
			resources,
			resourcegraph.OperationApply,
			containerRunStartMessage(flags),
		)
	default:
		progress.renderer = resourcegraph.NewLog(
			c.out,
			resources,
			resourcegraph.OperationApply,
			containerRunStartMessage(flags),
		)
	}
	progress.renderer.Start()
	return progress
}

func newContainerRunProgress(spec appsvc.DockerRunSpec, flags runFlags) *containerRunProgress {
	image := containerRunProgressImage(spec.Config.Image, flags)
	return &containerRunProgress{
		renderer:    nil,
		imageID:     image.ID(),
		containerID: resource.ContainerID(spec.Config.Name),
	}
}

func containerRunProgressResources(spec appsvc.DockerRunSpec, flags runFlags) []resource.Resource {
	image := containerRunProgressImage(spec.Config.Image, flags)
	container := &resource.Container{
		HealthCheck: nil,
		Image:       resource.Ref(image),
		Enabled:     nil,
		Labels:      nil,
		Lifecycle: resource.ContainerLifecycleOptions{
			LifecycleOptions: resource.LifecycleOptions{
				HandleDestroyError: nil,
				RetainOnDestroy:    false,
			},
			WaitForReady: false,
		},
		Name:           spec.Config.Name,
		RestartPolicy:  "",
		User:           "",
		UsernsMode:     "",
		Networks:       nil,
		DependsOn:      nil,
		Ports:          nil,
		Volumes:        nil,
		Env:            nil,
		Command:        nil,
		ExtraHosts:     nil,
		NetworkAliases: nil,
	}
	return []resource.Resource{image, container}
}

func containerRunProgressImage(imageTag string, flags runFlags) resource.Resource {
	if flags.pullImage {
		return &resource.PulledImage{
			Enabled:    nil,
			Ref:        imageTag,
			PullPolicy: resource.PullAlways,
		}
	}
	return &resource.BuiltImage{
		Enabled:     nil,
		ContextPath: ".",
		Dockerfile:  "",
		Tag:         imageTag,
		Build: containertypes.BuildOptions{
			CacheFrom: nil,
			CacheTo:   nil,
		},
		DependsOn: nil,
	}
}

func containerRunStartMessage(flags runFlags) string {
	if flags.pullImage {
		return "Pulling and starting app container..."
	}
	if flags.skipBuild {
		return "Starting app container..."
	}
	return "Building and starting app container..."
}

func (p *containerRunProgress) Enabled() bool {
	return p != nil && p.renderer != nil
}

func (p *containerRunProgress) Stop() {
	if p.Enabled() {
		p.renderer.Stop()
	}
}

func (p *containerRunProgress) Fail(err error) {
	if !p.Enabled() {
		return
	}
	if err != nil {
		p.renderer.FailAll(err.Error())
	}
	p.renderer.Stop()
}

func (p *containerRunProgress) DestroyStart(id resource.ResourceID) {
	p.emit(executor.EventDestroyStart, id, nil, nil)
}

func (p *containerRunProgress) DestroyDone(id resource.ResourceID) {
	p.emit(executor.EventDestroyDone, id, nil, nil)
}

func (p *containerRunProgress) DestroyFailed(id resource.ResourceID, err error) {
	p.emit(executor.EventDestroyFailed, id, err, nil)
}

func (p *containerRunProgress) ApplyStart(id resource.ResourceID) {
	p.emit(executor.EventApplyStart, id, nil, nil)
}

func (p *containerRunProgress) ApplyDone(id resource.ResourceID) {
	p.emit(executor.EventApplyDone, id, nil, nil)
}

func (p *containerRunProgress) ApplyFailed(id resource.ResourceID, err error) {
	p.emit(executor.EventApplyFailed, id, err, nil)
}

func (p *containerRunProgress) ApplyProgress(id resource.ResourceID, update containertypes.ProgressUpdate) {
	progress := executor.Progress{
		Message:       update.Message,
		Current:       update.Current,
		Total:         update.Total,
		Indeterminate: update.Indeterminate,
	}
	p.emit(executor.EventApplyProgress, id, nil, &progress)
}

func (p *containerRunProgress) emit(
	eventType executor.EventType,
	id resource.ResourceID,
	err error,
	progress *executor.Progress,
) {
	if !p.Enabled() {
		return
	}
	p.renderer.OnEvent(executor.Event{
		Error:    err,
		Progress: progress,
		Resource: id,
		Type:     eventType,
	})
}

func (c *RunCommand) runDocker(
	ctx context.Context,
	target appsvc.RunTarget,
	args []string,
	topology envtopology.Local,
	flags runFlags,
) error {
	run, setupErr := c.localRun(ctx, target.Detection.AppRoot, flags)
	if setupErr != nil {
		return setupErr
	}
	spec, specErr := c.service.BuildDockerRunSpec(target.Detection, args, topology, appsvc.DockerRunOptions{
		OTLPEndpoint:            c.collectorEndpoint(ctx, topology),
		ImageTag:                flags.imageTag,
		RandomHostPort:          flags.randomHostPort,
		AppFrontendAssetBaseUrl: runAppFrontendAssetBaseUrl(topology, flags),
		Setup:                   run.Setup,
	})
	if specErr != nil {
		return fmt.Errorf("build docker run spec: %w", specErr)
	}

	if err := validateDockerRunImageFlags(flags); err != nil {
		return err
	}
	client, err := c.containerClient(ctx)
	if err != nil {
		return fmt.Errorf("connect to container runtime: %w", err)
	}
	if prepareErr := c.service.PrepareDockerRun(ctx, &spec, client); prepareErr != nil {
		return fmt.Errorf("prepare app container: %w", prepareErr)
	}

	progress := c.startContainerRunProgress(spec, flags)
	quietLifecycleOutput := flags.jsonOutput || progress.Enabled()

	if prepareErr := c.prepareDockerRunImage(
		ctx,
		client,
		target.Detection,
		run.DefaultDockerfile,
		spec.Config.Image,
		flags,
		progress,
	); prepareErr != nil {
		progress.Fail(prepareErr)
		return prepareErr
	}

	containerID, info, err := c.createDockerAppContainer(ctx, client, spec, progress)
	if err != nil {
		progress.Fail(err)
		return err
	}

	runInfo := containerAppRunInfo(containerID, info)
	baseURL, err := c.waitForDockerAppReady(
		ctx,
		client,
		containerID,
		info,
		target.AppID,
		topology,
		runInfo,
		flags.startupTimeout,
		quietLifecycleOutput,
	)
	if err != nil {
		progress.ApplyFailed(progress.containerID, err)
		progress.Fail(err)
		return c.withAppContainerCleanup(ctx, client, containerID, err)
	}
	progress.ApplyDone(progress.containerID)
	progress.Stop()

	displayURL := appRunDisplayURL(topology, target.AppID)
	if !flags.jsonOutput && progress.Enabled() {
		c.printAppReady(target.AppID, displayURL, containerRunDetails(info.Name)...)
	}

	return c.runStartedContainerApp(ctx, client, target, containerID, info, baseURL, displayURL, flags)
}

func (c *RunCommand) runStartedContainerApp(
	ctx context.Context,
	client containerruntime.ContainerClient,
	target appsvc.RunTarget,
	containerID string,
	info containerruntime.ContainerInfo,
	baseURL string,
	displayURL string,
	flags runFlags,
) error {
	if flags.detach {
		return c.detachedDockerOutput(
			target.AppID,
			containerID,
			info,
			appRunOutputURL(baseURL, displayURL, flags.jsonOutput),
			flags,
		).Print(c.out)
	}
	defer c.unregisterAppBestEffort(ctx, target.AppID)

	runErr := c.followContainer(ctx, client, containerID)
	removeErr := c.removeForegroundContainer(ctx, client, containerID)
	if removeErr != nil {
		if errors.Is(runErr, errAppRunStopped) {
			c.out.Warningf("%v", removeErr)
			return errAppRunStopped
		}
		return errors.Join(runErr, removeErr)
	}
	return runErr
}

func (c *RunCommand) createDockerAppContainer(
	ctx context.Context,
	client containerruntime.ContainerClient,
	spec appsvc.DockerRunSpec,
	progress *containerRunProgress,
) (string, containerruntime.ContainerInfo, error) {
	progress.DestroyStart(progress.containerID)
	if removeErr := client.ContainerRemove(ctx, spec.Config.Name, true); removeErr != nil &&
		!errors.Is(removeErr, containerruntime.ErrContainerNotFound) {
		progress.DestroyFailed(progress.containerID, removeErr)
		return "", containerruntime.ContainerInfo{}, fmt.Errorf("remove existing app container: %w", removeErr)
	} else if removeErr == nil {
		progress.DestroyDone(progress.containerID)
	}

	progress.ApplyStart(progress.containerID)
	containerID, err := client.CreateContainer(ctx, spec.Config)
	if err != nil {
		progress.ApplyFailed(progress.containerID, err)
		return "", containerruntime.ContainerInfo{}, fmt.Errorf("create app container: %w", err)
	}

	info, err := client.ContainerInspect(ctx, containerID)
	if err != nil {
		progress.ApplyFailed(progress.containerID, err)
		return "", containerruntime.ContainerInfo{}, c.withAppContainerCleanup(
			ctx,
			client,
			containerID,
			fmt.Errorf("inspect app container: %w", err),
		)
	}
	return containerID, info, nil
}

func (c *RunCommand) withAppContainerCleanup(
	ctx context.Context,
	client containerruntime.ContainerClient,
	containerID string,
	err error,
) error {
	if removeErr := c.removeForegroundContainer(ctx, client, containerID); removeErr != nil {
		if errors.Is(err, errAppRunStopped) {
			return removeErr
		}
		return errors.Join(err, removeErr)
	}
	return err
}

func (c *RunCommand) waitForDockerAppReady(
	ctx context.Context,
	client containerruntime.ContainerClient,
	containerID string,
	info containerruntime.ContainerInfo,
	appID string,
	topology envtopology.Local,
	runInfo studioctlserver.AppRegistration,
	startupTimeout time.Duration,
	jsonOutput bool,
) (string, error) {
	candidate, ok := appcontainers.CandidateFromContainer(info)
	if !ok {
		return "", errAppContainerEndpointUnavailable
	}

	baseURL, err := c.registerContainerAndWaitForApp(
		ctx,
		appID,
		candidate.HostPort,
		info.Name,
		topology,
		runInfo,
		containerReadinessMonitor(client, containerID),
		startupTimeout,
		jsonOutput,
	)
	if err != nil {
		return "", err
	}
	return baseURL, nil
}

func (c *RunCommand) detachedDockerOutput(
	appID string,
	containerID string,
	info containerruntime.ContainerInfo,
	baseURL string,
	flags runFlags,
) runDetachedOutput {
	output := runDetachedOutput{
		AppID:       appID,
		Mode:        runModeContainer,
		URL:         baseURL,
		LogPath:     "",
		ContainerID: containerID,
		Name:        info.Name,
		ProcessID:   0,
		HostPort:    0,
		JSONOutput:  flags.jsonOutput,
	}
	if candidate, ok := appcontainers.CandidateFromContainer(info); ok {
		output.HostPort = candidate.HostPort
	}
	return output
}

func containerAppRunInfo(containerID string, info containerruntime.ContainerInfo) studioctlserver.AppRegistration {
	runInfo := studioctlserver.AppRegistration{
		AppID:          "",
		ContainerID:    containerID,
		HostPort:       0,
		ProcessID:      0,
		TimeoutSeconds: 0,
	}
	if candidate, ok := appcontainers.CandidateFromContainer(info); ok {
		runInfo.HostPort = candidate.HostPort
	}
	return runInfo
}

func (c *RunCommand) removeForegroundContainer(
	ctx context.Context,
	client containerruntime.ContainerClient,
	containerID string,
) error {
	cleanupCtx, cancel := context.WithTimeout(context.WithoutCancel(ctx), foregroundContainerCleanupTimeout)
	defer cancel()

	if err := client.ContainerRemove(cleanupCtx, containerID, true); err != nil &&
		!errors.Is(err, containerruntime.ErrContainerNotFound) {
		return fmt.Errorf("remove app container: %w", err)
	}
	return nil
}

func validateDockerRunImageFlags(flags runFlags) error {
	if flags.pullImage && flags.imageTag == "" {
		return fmt.Errorf("%w: --pull requires --image-tag", ErrInvalidFlagValue)
	}
	if flags.pullImage && !flags.skipBuild {
		return fmt.Errorf("%w: --pull requires --skip-build", ErrInvalidFlagValue)
	}
	return nil
}

func (c *RunCommand) prepareDockerRunImage(
	ctx context.Context,
	client containerruntime.ContainerClient,
	result repocontext.Detection,
	studioDefault *appimage.DefaultDockerfile,
	imageTag string,
	flags runFlags,
	progress *containerRunProgress,
) error {
	if flags.pullImage {
		c.out.Verbosef("Pulling app image %s", imageTag)
		progress.ApplyStart(progress.imageID)
		if pullErr := client.ImagePullWithProgress(ctx, imageTag, func(update containertypes.ProgressUpdate) {
			progress.ApplyProgress(progress.imageID, update)
		}); pullErr != nil {
			progress.ApplyFailed(progress.imageID, pullErr)
			return fmt.Errorf("pull app image: %w", pullErr)
		}
		progress.ApplyDone(progress.imageID)
	}
	if flags.skipBuild {
		return nil
	}

	if !appimage.HasDockerfile(result.AppRoot) {
		if studioDefault == nil {
			return appsvc.ErrNoDockerfile
		}
		c.out.Verbosef("The app has no Dockerfile. Building it with Studio's default for %s", studioDefault.Line)
	}
	spec, err := appimage.BuildSpecForApp(result, imageTag, studioDefault)
	if err != nil {
		return fmt.Errorf("build docker image spec: %w", err)
	}
	cleanupDockerfile, prepareErr := appimage.MaterializeDockerfile(&spec)
	if prepareErr != nil {
		return fmt.Errorf("materialize dockerfile: %w", prepareErr)
	}
	defer cleanupGeneratedDockerfile(c.out, cleanupDockerfile)

	c.out.Verbosef("Building app image %s", spec.ImageTag)
	progress.ApplyStart(progress.imageID)
	if buildErr := client.BuildWithProgress(
		ctx,
		spec.ContextPath,
		spec.Dockerfile,
		spec.ImageTag,
		func(update containertypes.ProgressUpdate) {
			progress.ApplyProgress(progress.imageID, update)
		},
		spec.Build,
	); buildErr != nil {
		progress.ApplyFailed(progress.imageID, buildErr)
		return fmt.Errorf("build app image: %w", buildErr)
	}
	progress.ApplyDone(progress.imageID)
	return nil
}

func cleanupGeneratedDockerfile(out *ui.Output, cleanup func() error) {
	if err := cleanup(); err != nil && !errors.Is(err, os.ErrNotExist) {
		out.Verbosef("failed to remove generated dockerfile: %v", err)
	}
}

func (c *RunCommand) followContainer(
	ctx context.Context,
	client containerruntime.ContainerClient,
	containerID string,
) error {
	logs, err := client.ContainerLogs(ctx, containerID, true, "all")
	if err != nil {
		return fmt.Errorf("stream app container logs: %w", err)
	}

	logErr := make(chan error, 1)
	go func() {
		_, copyErr := io.Copy(os.Stdout, logs)
		logErr <- copyErr
	}()

	exitCode, err := client.ContainerWait(ctx, containerID)
	if cerr := logs.Close(); cerr != nil {
		c.out.Verbosef("failed to close app container logs: %v", cerr)
	}
	copyErr := <-logErr
	if err != nil {
		if ctx.Err() != nil {
			return errAppRunStopped
		}
		return fmt.Errorf("wait for app container: %w", err)
	}
	if copyErr != nil {
		return fmt.Errorf("copy app container logs: %w", copyErr)
	}
	if exitCode != 0 {
		return fmt.Errorf("%w with status %d", errAppContainerExited, exitCode)
	}
	return nil
}
