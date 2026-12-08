package cmd

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"strconv"
	"strings"
	"sync"

	"altinn.studio/devenv/pkg/container"
	envtypes "altinn.studio/studioctl/internal/cmd/env"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/containerclient"
	"altinn.studio/studioctl/internal/envlease"
	"altinn.studio/studioctl/internal/envtopology"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

const (
	runtimeLocaltest    = "localtest"
	envStatusSubcommand = authStatusSubcommand
)

var (
	errNoHostsFileTarget = errors.New("no hosts file target available")
	errResetUnsupported  = errors.New("reset is not supported for runtime")
)

// EnvCommand implements the 'env' subcommand.
type EnvCommand struct {
	hostsFileTargets func() ([]osutil.HostsTarget, error)
	containerClient  containerclient.Connect
	cfg              *config.Config
	out              *ui.Output
}

type envUpOutput struct {
	Runtime string `json:"runtime"`
	// Warnings are what the environment warned about on stderr, such as an unusable STUDIO_CA_BUNDLE.
	Warnings       []string `json:"warnings,omitempty"`
	Running        bool     `json:"running"`
	Started        bool     `json:"started"`
	AlreadyRunning bool     `json:"alreadyRunning"`
	JSONOutput     bool     `json:"-"`
}

func (o envUpOutput) Print(out *ui.Output) error {
	if o.JSONOutput {
		return printJSONOutput(out, "env up", o)
	}
	if o.AlreadyRunning {
		out.Printlnf("%s already running.", o.Runtime)
	}
	return nil
}

type envDownOutput struct {
	Runtime        string `json:"runtime"`
	Stopped        bool   `json:"stopped"`
	AlreadyStopped bool   `json:"alreadyStopped"`
	JSONOutput     bool   `json:"-"`
}

func (o envDownOutput) Print(out *ui.Output) error {
	if o.JSONOutput {
		return printJSONOutput(out, "env down", o)
	}
	if o.AlreadyStopped {
		out.Printlnf("%s is already stopped.", o.Runtime)
	}
	return nil
}

type envStatusOutput struct {
	Status     *envlocaltest.Status `json:"-"`
	Runtime    string               `json:"-"`
	JSONOutput bool                 `json:"-"`
}

func (o envStatusOutput) Print(out *ui.Output) error {
	if o.JSONOutput {
		return printJSONOutput(out, "env status", o.Status)
	}
	if !o.Status.AnyRunning {
		out.Printlnf("%s is not running.", o.Runtime)
		return nil
	}
	if !o.Status.Running {
		out.Printlnf("%s is running with issues.", o.Runtime)
	} else {
		out.Printlnf("%s is running.", o.Runtime)
	}
	if o.Status.URL != "" {
		out.Printlnf("Access the platform at: %s", o.Status.URL)
	}
	out.Println("")
	renderLocaltestStatus(out, o.Status)
	return nil
}

type envResetOutput struct {
	Runtime    string `json:"runtime"`
	Reset      bool   `json:"reset"`
	JSONOutput bool   `json:"-"`
}

type envHostsFlags struct {
	runtime    string
	jsonOutput bool
}

type envHostsStatusHostOutput struct {
	Detail string `json:"detail,omitempty"`
	Host   string `json:"host"`
	State  string `json:"state"`
}

type envHostsStatusOutput struct {
	Path     string                     `json:"path,omitempty"`
	Runtime  string                     `json:"runtime"`
	Hosts    []envHostsStatusHostOutput `json:"hosts"`
	Warnings []string                   `json:"warnings,omitempty"`
}

type envHostsMutationTargetOutput struct {
	Error  string                        `json:"error,omitempty"`
	Label  string                        `json:"label"`
	Path   string                        `json:"path"`
	Result envlocaltest.HostsWriteResult `json:"result"`
}

type envHostsMutationOutput struct {
	Runtime  string                         `json:"runtime"`
	Targets  []envHostsMutationTargetOutput `json:"targets"`
	Warnings []string                       `json:"warnings,omitempty"`
}

func (o envResetOutput) Print(out *ui.Output) error {
	if o.JSONOutput {
		return printJSONOutput(out, "env reset", o)
	}
	return nil
}

// NewEnvCommand creates a new env command.
func NewEnvCommand(cfg *config.Config, out *ui.Output, containerClient containerclient.Connect) *EnvCommand {
	return &EnvCommand{
		hostsFileTargets: osutil.LocalHostsFileTargets,
		containerClient:  containerClient,
		cfg:              cfg,
		out:              out,
	}
}

// Name returns the command name.
func (c *EnvCommand) Name() string { return "env" }

// Synopsis returns a short description.
func (c *EnvCommand) Synopsis() string { return "Manage development environment" }

// Usage returns the full help text.
func (c *EnvCommand) Usage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s env <subcommand> [options]", osutil.CurrentBin()),
		"",
		"Manage development environments.",
		"",
		"Subcommands:",
		"  up       Start the environment",
		"  down     Stop the environment",
		"  hosts    Manage localtest hosts-file entries",
		"  reset    Delete persisted environment data",
		"  status   Show environment status",
		"  logs     Stream environment logs",
		"  use      Mark the environment as in use until this process exits",
		"",
		"Common options:",
		"  -r, --runtime    Runtime to use (default: localtest)",
		"",
		"Options for 'env up':",
		"  -d, --detach     Run in background (default: true)",
		"  --port PORT      Serve localtest on this host port until env down (default: "+
			envtopology.DefaultIngressPortString()+")",
		"  --monitoring     Start monitoring stack",
		"  --pgadmin        Start pgAdmin for the workflow-engine database",
		"  --open           Open localtest in browser after starting",
		"  --force          Change containers even while others use the environment",
		"",
		"Options for 'env down':",
		"  --force          Stop even while others use the environment",
		"",
		"Options for 'env reset':",
		"  -y, --yes        Skip confirmation prompt",
		"  --force          Reset even while others use the environment",
		"",
		fmt.Sprintf("Run '%s env <subcommand> --help' for more information.", osutil.CurrentBin()),
	)
}

// Run executes the command.
func (c *EnvCommand) Run(ctx context.Context, args []string) error {
	if len(args) == 0 {
		c.out.Print(c.Usage())
		return nil
	}

	subCmd := args[0]
	subArgs := args[1:]

	switch subCmd {
	case "up":
		return c.runUp(ctx, subArgs)
	case "down":
		return c.runDown(ctx, subArgs)
	case "hosts":
		return c.runHosts(ctx, subArgs)
	case "reset":
		return c.runReset(ctx, subArgs)
	case envStatusSubcommand:
		return c.runStatus(ctx, subArgs)
	case "logs":
		return c.runLogs(ctx, subArgs)
	case "use":
		return c.runUse(ctx, subArgs)
	case "-h", flagHelp, helpSubcmd:
		c.out.Print(c.Usage())
		return nil
	default:
		return fmt.Errorf("%w: %s", ErrUnknownSubcommand, subCmd)
	}
}

// getEnv returns the environment implementation for the given runtime.
//
//nolint:ireturn // factory function returns interface by design
func (c *EnvCommand) getEnv(
	runtime string,
	client container.ContainerClient,
) (envtypes.Env, error) {
	return c.getEnvWithOutput(runtime, client, c.out)
}

//nolint:ireturn // factory helper returns interface by design
func (c *EnvCommand) getEnvWithOutput(
	runtime string,
	client container.ContainerClient,
	out *ui.Output,
) (envtypes.Env, error) {
	switch runtime {
	case runtimeLocaltest:
		return envlocaltest.NewEnv(c.cfg, out, client), nil
	default:
		return nil, fmt.Errorf("%w: %s", ErrUnsupportedRuntime, runtime)
	}
}

func (c *EnvCommand) withContainerClient(
	ctx context.Context,
	run func(client container.ContainerClient) error,
) error {
	client, err := c.containerClient(ctx)
	if err != nil {
		return fmt.Errorf("connect to container runtime: %w", err)
	}

	return run(client)
}

// envUpFlags holds parsed flags for the env up command.
type envUpFlags struct {
	runtime           string
	port              int
	detach            bool
	devWorkflowEngine bool
	monitoring        bool
	pgAdmin           bool
	openBrowser       bool
	jsonOutput        bool
	force             bool
}

func (c *EnvCommand) parseUpFlags(args []string) (envUpFlags, bool, error) {
	fs := flag.NewFlagSet("env up", flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	fs.Usage = func() {
		if c.out == nil {
			return
		}
		c.out.Print(joinLines(
			fmt.Sprintf("Usage: %s env up [options]", osutil.CurrentBin()),
			"",
			"Start the localtest environment.",
			"",
			"Options:",
			"  -r, --runtime    Runtime to use (default: localtest)",
			"  -d, --detach     Run in background (default: true)",
			"  --port PORT      Serve localtest on this host port until env down (default: "+
				envtopology.DefaultIngressPortString()+")",
			"  --monitoring     Start monitoring stack",
			"  --pgadmin        Start pgAdmin for the workflow-engine database",
			"  --open           Open localtest in browser after starting",
			"  --force          Change containers even while others use the environment",
			"  --json           Output as JSON",
		))
	}
	var f envUpFlags
	fs.StringVar(&f.runtime, "r", runtimeLocaltest, "Runtime to use")
	fs.StringVar(&f.runtime, "runtime", runtimeLocaltest, "Runtime to use")
	fs.BoolVar(&f.detach, "d", true, "Run in background")
	fs.BoolVar(&f.detach, "detach", true, "Run in background")
	fs.BoolVar(&f.monitoring, "monitoring", false, "Start monitoring stack")
	fs.BoolVar(&f.pgAdmin, "pgadmin", false, "Start pgAdmin for the workflow-engine database")
	fs.BoolVar(&f.openBrowser, "open", false, "Open localtest in browser after starting")
	fs.BoolVar(&f.jsonOutput, "json", false, "Output as JSON")
	fs.BoolVar(&f.devWorkflowEngine, "dev-workflow-engine", false, "Route workflow-engine to a host process")
	fs.IntVar(&f.port, "port", 0, "Serve localtest on this host port")
	fs.BoolVar(&f.force, "force", false, "Change containers even while others use the environment")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return f, true, nil // help was shown
		}
		return f, false, fmt.Errorf("parsing flags: %w", err)
	}
	portSet := false
	fs.Visit(func(set *flag.Flag) {
		if set.Name == "port" {
			portSet = true
		}
	})
	if portSet {
		if err := envlocaltest.ValidatePublicPort(f.port, "--port"); err != nil {
			return f, false, fmt.Errorf("%w: %w", ErrInvalidFlagValue, err)
		}
	}

	return f, false, nil
}

func (c *EnvCommand) runUp(ctx context.Context, args []string) error {
	flags, helpShown, err := c.parseUpFlags(args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}
	if flags.jsonOutput && !flags.detach {
		return fmt.Errorf("%w: --json requires --detach=true", ErrInvalidFlagValue)
	}

	return c.withContainerClient(ctx, func(client container.ContainerClient) error {
		switch flags.runtime {
		case runtimeLocaltest:
			return c.runLocaltestUp(ctx, client, flags)
		default:
			return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.runtime)
		}
	})
}

// localtestPortChanged reports whether env up asks for another port than localtest was last started with. A running
// environment then has to be started again rather than reported as already running.
func localtestPortChanged(cfg *config.Config, port int) (bool, error) {
	if port == 0 {
		return false, nil
	}
	topology, err := envlocaltest.RecordedTopology(cfg)
	if err != nil {
		return false, fmt.Errorf("read localtest port: %w", err)
	}
	return topology.IngressPort() != strconv.Itoa(port), nil
}

func (c *EnvCommand) runLocaltestUp(
	ctx context.Context,
	client container.ContainerClient,
	flags envUpFlags,
) error {
	// With --json, the environment's warnings go to stderr and into the JSON, as env hosts does.
	envOut := c.out
	if flags.jsonOutput {
		envOut = c.out.ForJSON()
	}
	env := envlocaltest.NewEnv(c.cfg, envOut, client)

	upOpts := envtypes.UpOptions{
		Started:           nil,
		GuardStop:         c.stopUnlessInUse,
		Detach:            flags.detach,
		DevWorkflowEngine: flags.devWorkflowEngine,
		Monitoring:        flags.monitoring,
		OpenBrowser:       flags.openBrowser,
		PgAdmin:           flags.pgAdmin,
		Port:              flags.port,
	}

	release, err := c.lockAndPreflight(ctx, env, upOpts, flags.force)
	if err != nil {
		return err
	}
	defer release()
	upOpts.Started = release

	status, err := env.StatusForUp(ctx, upOpts)
	if err != nil {
		return fmt.Errorf("get status: %w", err)
	}
	portChanged, err := localtestPortChanged(c.cfg, flags.port)
	if err != nil {
		return err
	}
	if status.Running && !flags.devWorkflowEngine && !portChanged {
		return envUpOutput{
			Runtime:        runtimeLocaltest,
			Warnings:       envOut.Warnings(),
			Running:        true,
			Started:        false,
			AlreadyRunning: true,
			JSONOutput:     flags.jsonOutput,
		}.Print(c.out)
	}
	if status.AnyRunning {
		if err := c.refuseIfInUse("up", flags.force); err != nil {
			return err
		}
	}

	if err := env.Up(ctx, upOpts); err != nil {
		return fmt.Errorf("env up: %w", err)
	}
	if portChanged && status.AnyRunning && !flags.jsonOutput {
		c.out.Warning("Restart any app you started before the port changed: it still uses the previous port.")
	}
	return envUpOutput{
		Runtime:        runtimeLocaltest,
		Warnings:       envOut.Warnings(),
		Running:        true,
		Started:        true,
		AlreadyRunning: false,
		JSONOutput:     flags.jsonOutput,
	}.Print(c.out)
}

// lockAndPreflight takes the environment lock, which env up holds until its containers run, and runs the preflight
// checks. A preflight that would reset the workflow-engine data of an environment that exists first checks that no
// one else uses it.
func (c *EnvCommand) lockAndPreflight(
	ctx context.Context,
	env *envlocaltest.Env,
	upOpts envtypes.UpOptions,
	force bool,
) (func(), error) {
	lock, err := envlease.NewStore(c.cfg).Lock(ctx)
	if err != nil {
		return nil, fmt.Errorf("%w", err)
	}
	release := sync.OnceFunc(func() { closeLock(c.out, lock) })

	resetPending, err := env.WorkflowEngineResetPending()
	if err == nil && resetPending {
		err = c.refuseIfExistingInUse(ctx, env, "up", force)
	}
	if err == nil {
		err = env.Preflight(ctx, upOpts)
		if err != nil {
			err = fmt.Errorf("preflight check: %w", err)
		}
	}
	if err != nil {
		release()
		return nil, fmt.Errorf("%w", err)
	}
	return release, nil
}

// envDownFlags holds parsed flags for the env down command.
type envDownFlags struct {
	runtime    string
	jsonOutput bool
	force      bool
}

func (c *EnvCommand) parseDownFlags(args []string) (envDownFlags, bool, error) {
	fs := flag.NewFlagSet("env down", flag.ContinueOnError)
	var f envDownFlags
	fs.StringVar(&f.runtime, "r", runtimeLocaltest, "Runtime to use")
	fs.StringVar(&f.runtime, "runtime", runtimeLocaltest, "Runtime to use")
	fs.BoolVar(&f.jsonOutput, "json", false, "Output as JSON")
	fs.BoolVar(&f.force, "force", false, "Stop even while others use the environment")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return f, true, nil
		}
		return f, false, fmt.Errorf("parsing flags: %w", err)
	}

	return f, false, nil
}

func (c *EnvCommand) runDown(ctx context.Context, args []string) error {
	flags, helpShown, err := c.parseDownFlags(args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}

	return c.withContainerClient(ctx, func(client container.ContainerClient) error {
		env, err := c.getEnvWithOutput(flags.runtime, client, commandOutput(c.out, flags.jsonOutput))
		if err != nil {
			return err
		}
		lock, err := envlease.NewStore(c.cfg).Lock(ctx)
		if err != nil {
			return fmt.Errorf("%w", err)
		}
		defer closeLock(c.out, lock)
		if err := c.refuseIfExistingInUse(ctx, env, "down", flags.force); err != nil {
			return err
		}
		if err := env.Down(ctx); err != nil {
			if errors.Is(err, envtypes.ErrAlreadyStopped) {
				return envDownOutput{
					Runtime:        flags.runtime,
					Stopped:        false,
					AlreadyStopped: true,
					JSONOutput:     flags.jsonOutput,
				}.Print(c.out)
			}
			return fmt.Errorf("env down: %w", err)
		}
		return envDownOutput{
			Runtime:        flags.runtime,
			Stopped:        true,
			AlreadyStopped: false,
			JSONOutput:     flags.jsonOutput,
		}.Print(c.out)
	})
}

// refuseIfExistingInUse refuses while others use the environment, unless it has no containers, which nothing can
// pull away from them.
func (c *EnvCommand) refuseIfExistingInUse(
	ctx context.Context,
	env envtypes.Env,
	subcommand string,
	force bool,
) error {
	err := c.refuseIfInUse(subcommand, force)
	localtest, ok := env.(*envlocaltest.Env)
	if !errors.Is(err, errEnvironmentInUse) || !ok {
		return err
	}
	hasResources, checkErr := localtest.HasResources(ctx)
	if checkErr != nil {
		return fmt.Errorf("%w", checkErr)
	}
	if hasResources {
		return err
	}
	return nil
}

// envResetFlags holds parsed flags for the env reset command.
type envResetFlags struct {
	runtime    string
	yes        bool
	jsonOutput bool
	force      bool
}

func (c *EnvCommand) parseResetFlags(args []string) (envResetFlags, bool, error) {
	fs := flag.NewFlagSet("env reset", flag.ContinueOnError)
	var f envResetFlags
	fs.StringVar(&f.runtime, "r", runtimeLocaltest, "Runtime to use")
	fs.StringVar(&f.runtime, "runtime", runtimeLocaltest, "Runtime to use")
	fs.BoolVar(&f.yes, "y", false, "Skip confirmation prompt")
	fs.BoolVar(&f.yes, "yes", false, "Skip confirmation prompt")
	fs.BoolVar(&f.jsonOutput, "json", false, "Output as JSON")
	fs.BoolVar(&f.force, "force", false, "Reset even while others use the environment")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return f, true, nil
		}
		return f, false, fmt.Errorf("parsing flags: %w", err)
	}

	return f, false, nil
}

func (c *EnvCommand) runReset(ctx context.Context, args []string) error {
	flags, helpShown, err := c.parseResetFlags(args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}
	if err := validateResetRuntime(flags.runtime); err != nil {
		return err
	}
	if proceed, err := c.confirmResetIfNeeded(ctx, flags); err != nil {
		return err
	} else if !proceed {
		return nil
	}

	return c.withContainerClient(ctx, func(client container.ContainerClient) error {
		env, err := c.getEnvWithOutput(flags.runtime, client, commandOutput(c.out, flags.jsonOutput))
		if err != nil {
			return err
		}

		resetter, ok := env.(envtypes.Resetter)
		if !ok {
			return fmt.Errorf("%w: %s", errResetUnsupported, flags.runtime)
		}
		lock, err := envlease.NewStore(c.cfg).Lock(ctx)
		if err != nil {
			return fmt.Errorf("%w", err)
		}
		defer closeLock(c.out, lock)
		if err := c.refuseIfInUse("reset", flags.force); err != nil {
			return err
		}

		if err := resetter.Reset(ctx); err != nil {
			return fmt.Errorf("env reset: %w", err)
		}

		return envResetOutput{
			Runtime:    flags.runtime,
			Reset:      true,
			JSONOutput: flags.jsonOutput,
		}.Print(c.out)
	})
}

func validateResetRuntime(runtime string) error {
	switch runtime {
	case runtimeLocaltest:
		return nil
	default:
		return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, runtime)
	}
}

func (c *EnvCommand) confirmResetIfNeeded(ctx context.Context, flags envResetFlags) (bool, error) {
	if flags.jsonOutput && !flags.yes {
		return false, fmt.Errorf("%w: --json requires --yes", ErrInvalidFlagValue)
	}
	if flags.yes {
		return true, nil
	}

	input, cleanup, err := ui.InteractiveInput()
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
		fmt.Sprintf("Delete persisted %s environment data? [y/N]: ", flags.runtime),
	)
	if err != nil {
		return false, fmt.Errorf("confirm reset: %w", err)
	}
	if !confirmed {
		c.out.Println("Reset cancelled")
		return false, nil
	}

	return true, nil
}

// envStatusFlags holds parsed flags for the env status command.
type envStatusFlags struct {
	runtime    string
	jsonOutput bool
}

func (c *EnvCommand) parseStatusFlags(args []string) (envStatusFlags, bool, error) {
	fs := flag.NewFlagSet("env status", flag.ContinueOnError)
	var f envStatusFlags
	fs.StringVar(&f.runtime, "r", runtimeLocaltest, "Runtime to use")
	fs.StringVar(&f.runtime, "runtime", runtimeLocaltest, "Runtime to use")
	fs.BoolVar(&f.jsonOutput, "json", false, "Output as JSON")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return f, true, nil
		}
		return f, false, fmt.Errorf("parsing flags: %w", err)
	}

	return f, false, nil
}

func (c *EnvCommand) runStatus(ctx context.Context, args []string) error {
	flags, helpShown, err := c.parseStatusFlags(args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}

	return c.withContainerClient(ctx, func(client container.ContainerClient) error {
		switch flags.runtime {
		case runtimeLocaltest:
			return c.runLocaltestStatus(ctx, client, flags.jsonOutput)
		default:
			return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.runtime)
		}
	})
}

func (c *EnvCommand) runLocaltestStatus(
	ctx context.Context,
	client container.ContainerClient,
	jsonOutput bool,
) error {
	env := envlocaltest.NewEnv(c.cfg, c.out, client)
	status, err := env.Status(ctx)
	if err != nil {
		return fmt.Errorf("get status: %w", err)
	}

	return envStatusOutput{
		Runtime:    runtimeLocaltest,
		Status:     status,
		JSONOutput: jsonOutput,
	}.Print(c.out)
}

func renderLocaltestStatus(out *ui.Output, status *envlocaltest.Status) {
	table := ui.NewTable(
		ui.NewColumn("Container"),
		ui.NewColumn("Status"),
		ui.NewColumn("Image"),
	)
	for _, ctr := range status.Containers {
		table.Row(ui.Text(ctr.Name), ui.Text(ctr.Status), ui.Text(containerImageCell(ctr)))
	}
	out.RenderTable(table)
}

// containerImageCell renders what a container is running: its build, and the reference it was
// started from when studioctl could confirm that reference still resolves to that build.
func containerImageCell(ctr envlocaltest.ContainerStatus) string {
	if ctr.ImageID == "" {
		return "-"
	}
	build := config.ShortImageID(ctr.ImageID)
	if ctr.Image == "" {
		return build
	}
	return ctr.Image + " (" + build + ")"
}

func (c *EnvCommand) hostsUsage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s env hosts <subcommand> [options]", osutil.CurrentBin()),
		"",
		"Manage localtest hosts-file entries.",
		"",
		"Subcommands:",
		"  add       Add studioctl-managed localtest hosts entries",
		"  status    Show localtest hosts-file status",
		"  remove    Remove studioctl-managed localtest hosts entries",
		"",
		"Options:",
		"  -r, --runtime    Runtime to use (default: localtest)",
		"  --json           Output as JSON",
		"",
		fmt.Sprintf("Run '%s env hosts <subcommand> --help' for more information.", osutil.CurrentBin()),
	)
}

func parseEnvHostsFlags(name string, args []string) (envHostsFlags, bool, error) {
	fs := flag.NewFlagSet(name, flag.ContinueOnError)
	var f envHostsFlags
	fs.StringVar(&f.runtime, "r", runtimeLocaltest, "Runtime to use")
	fs.StringVar(&f.runtime, "runtime", runtimeLocaltest, "Runtime to use")
	fs.BoolVar(&f.jsonOutput, "json", false, "Output as JSON")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return f, true, nil
		}
		return f, false, fmt.Errorf("parsing flags: %w", err)
	}
	return f, false, nil
}

func (c *EnvCommand) runHosts(ctx context.Context, args []string) error {
	if len(args) == 0 {
		c.out.Print(c.hostsUsage())
		return nil
	}

	subCmd := args[0]
	subArgs := args[1:]

	switch subCmd {
	case "add":
		return c.runHostsAdd(ctx, subArgs)
	case envStatusSubcommand:
		return c.runHostsStatus(ctx, subArgs)
	case "remove":
		return c.runHostsRemove(ctx, subArgs)
	case "-h", flagHelp, helpSubcmd:
		c.out.Print(c.hostsUsage())
		return nil
	default:
		return fmt.Errorf("%w: %s", ErrUnknownSubcommand, subCmd)
	}
}

func (c *EnvCommand) runHostsAdd(_ context.Context, args []string) error {
	flags, helpShown, err := parseEnvHostsFlags("env hosts add", args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}
	if flags.runtime != runtimeLocaltest {
		return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.runtime)
	}

	targets, spec, err := c.localtestHostsSpec()
	if err != nil {
		return err
	}
	addWarnings := localtestHostsAddWarnings()
	printHostWarnings(c.out, addWarnings)

	output := envHostsMutationOutput{
		Runtime:  flags.runtime,
		Targets:  make([]envHostsMutationTargetOutput, 0, len(targets)),
		Warnings: addWarnings,
	}

	for _, target := range targets {
		result, ensureErr := envlocaltest.EnsureManagedHosts(target.Path, spec.blockName, spec.address, spec.hostnames)
		if ensureErr == nil {
			output.Targets = append(output.Targets, envHostsMutationTargetOutput{
				Error:  "",
				Label:  target.Label,
				Path:   target.Path,
				Result: result,
			})
			if flags.jsonOutput {
				continue
			}
			if result.Changed {
				c.out.Successf("Added hosts entries to %s", target.Path)
				c.out.Printlnf("Backup saved to %s", result.BackupPath)
			} else {
				c.out.Printlnf("Managed localtest hosts entries already present in %s", target.Path)
			}
			continue
		}

		if handled := printOptionalHostWarning(c.out, target, "add", ensureErr); handled {
			output.Targets = append(output.Targets, envHostsMutationTargetOutput{
				Error: humanHostsError(target, "add", ensureErr).Error(),
				Label: target.Label,
				Path:  target.Path,
				Result: envlocaltest.HostsWriteResult{
					BackupPath: "",
					Changed:    false,
				},
			})
			continue
		}
		return formatHostsCommandError(target, "add", ensureErr)
	}

	if flags.jsonOutput {
		return printJSONOutput(c.out, "env hosts add", output)
	}
	return nil
}

func (c *EnvCommand) runHostsStatus(_ context.Context, args []string) error {
	flags, helpShown, err := parseEnvHostsFlags("env hosts status", args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}
	if flags.runtime != runtimeLocaltest {
		return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.runtime)
	}

	targets, spec, err := c.localtestHostsSpec()
	if err != nil {
		return err
	}

	output := envHostsStatusOutput{
		Path:     "",
		Runtime:  flags.runtime,
		Hosts:    make([]envHostsStatusHostOutput, 0, len(spec.hostnames)),
		Warnings: nil,
	}
	table := ui.NewTable(
		ui.NewColumn("Hostname"),
		ui.NewColumn("State"),
		ui.NewColumn("Details"),
	)

	target, status, err := c.inspectRequiredHostsTarget(targets, spec)
	if err != nil {
		return err
	}
	output.Path = target.Path
	output.Hosts = renderHostsByHostname(status, spec.address, spec.hostnames)
	if flags.jsonOutput {
		return printJSONOutput(c.out, "env hosts status", output)
	}
	appendHostsByHostnameRows(table, output.Hosts)
	c.out.RenderTable(table)
	return nil
}

func (c *EnvCommand) runHostsRemove(_ context.Context, args []string) error {
	flags, helpShown, err := parseEnvHostsFlags("env hosts remove", args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}
	if flags.runtime != runtimeLocaltest {
		return fmt.Errorf("%w: %s", ErrUnsupportedRuntime, flags.runtime)
	}

	targets, spec, err := c.localtestHostsSpec()
	if err != nil {
		return err
	}

	output := envHostsMutationOutput{
		Runtime:  flags.runtime,
		Targets:  make([]envHostsMutationTargetOutput, 0, len(targets)),
		Warnings: nil,
	}

	for _, target := range targets {
		result, removeErr := envlocaltest.RemoveManagedHosts(target.Path, spec.blockName)
		if removeErr == nil {
			output.Targets = append(output.Targets, envHostsMutationTargetOutput{
				Error:  "",
				Label:  target.Label,
				Path:   target.Path,
				Result: result,
			})
			if flags.jsonOutput {
				continue
			}
			if result.Changed {
				c.out.Successf("Removed managed hosts entries from %s", target.Path)
				c.out.Printlnf("Backup saved to %s", result.BackupPath)
			} else {
				c.out.Printlnf("No managed localtest hosts entries found in %s", target.Path)
			}
			continue
		}

		if handled := printOptionalHostWarning(c.out, target, "remove", removeErr); handled {
			output.Targets = append(output.Targets, envHostsMutationTargetOutput{
				Error: humanHostsError(target, "remove", removeErr).Error(),
				Label: target.Label,
				Path:  target.Path,
				Result: envlocaltest.HostsWriteResult{
					BackupPath: "",
					Changed:    false,
				},
			})
			continue
		}
		return formatHostsCommandError(target, "remove", removeErr)
	}

	if flags.jsonOutput {
		return printJSONOutput(c.out, "env hosts remove", output)
	}
	return nil
}

type localtestHostsSpec struct {
	address   string
	blockName string
	hostnames []string
}

func (c *EnvCommand) localtestHostsSpec() ([]osutil.HostsTarget, localtestHostsSpec, error) {
	hostsFileTargets := c.hostsFileTargets
	if hostsFileTargets == nil {
		hostsFileTargets = osutil.LocalHostsFileTargets
	}
	targets, err := hostsFileTargets()
	if err != nil {
		return nil, localtestHostsSpec{}, err
	}
	topology := envtopology.NewLocal(envtopology.DefaultIngressPortString())
	return targets, localtestHostsSpec{
		address:   envlocaltest.HostsLoopbackAddress,
		blockName: envlocaltest.HostsBlockName,
		hostnames: topology.HostFileHostnames(),
	}, nil
}

func localtestHostsAddWarnings() []string {
	if !osutil.IsWSL() {
		return nil
	}
	return []string{
		"WSL note: studioctl opens URLs in the Windows browser; if local domains do not resolve there, also update the Windows hosts file manually (usually C:\\Windows\\System32\\drivers\\etc\\hosts).",
	}
}

func (c *EnvCommand) inspectRequiredHostsTarget(
	targets []osutil.HostsTarget,
	spec localtestHostsSpec,
) (osutil.HostsTarget, envlocaltest.HostsFileStatus, error) {
	for _, target := range targets {
		status, err := envlocaltest.InspectHostsFile(target.Path, spec.blockName, spec.address, spec.hostnames)
		if err == nil {
			return target, status, nil
		}
		if handled := appendOptionalHostStatusWarning(c.out, target, err); handled {
			continue
		}
		return osutil.HostsTarget{}, envlocaltest.HostsFileStatus{}, fmt.Errorf(
			"inspect hosts file %q: %w",
			target.Path,
			err,
		)
	}
	return osutil.HostsTarget{}, envlocaltest.HostsFileStatus{}, errNoHostsFileTarget
}

func renderHostsByHostname(
	status envlocaltest.HostsFileStatus,
	address string,
	hostnames []string,
) []envHostsStatusHostOutput {
	conflicts := make(map[string][]string, len(status.Conflicts))
	for _, conflict := range status.Conflicts {
		conflicts[conflict.Host] = conflict.Addresses
	}
	missing := make(map[string]struct{}, len(status.Missing))
	for _, host := range status.Missing {
		missing[host] = struct{}{}
	}
	rows := make([]envHostsStatusHostOutput, 0, len(hostnames))
	for _, host := range hostnames {
		switch {
		case conflicts[host] != nil:
			rows = append(rows, envHostsStatusHostOutput{
				Detail: strings.Join(conflicts[host], ", "),
				Host:   host,
				State:  envlocaltest.HostsStateConflict,
			})
		case hasMissingHost(missing, host):
			rows = append(rows, envHostsStatusHostOutput{
				Detail: "",
				Host:   host,
				State:  envlocaltest.HostsStateMissing,
			})
		case status.Managed && status.State == envlocaltest.HostsStateInstalled:
			rows = append(rows, envHostsStatusHostOutput{
				Detail: address,
				Host:   host,
				State:  "managed",
			})
		default:
			rows = append(rows, envHostsStatusHostOutput{
				Detail: address,
				Host:   host,
				State:  envlocaltest.HostsStatePresent,
			})
		}
	}
	return rows
}

func hasMissingHost(missing map[string]struct{}, host string) bool {
	_, ok := missing[host]
	return ok
}

func appendHostsByHostnameRows(table *ui.Table, hosts []envHostsStatusHostOutput) {
	for _, host := range hosts {
		table.Row(ui.Text(host.Host), ui.Text(host.State), ui.Text(host.Detail))
	}
}

func printHostWarnings(out *ui.Output, warnings []string) {
	for _, warning := range warnings {
		out.Warning(warning)
	}
}

func appendOptionalHostStatusWarning(out *ui.Output, target osutil.HostsTarget, err error) bool {
	if !target.Required {
		out.Warningf("Skipping optional %s hosts file (%s): %v", target.Label, target.Path, err)
		return true
	}
	return false
}

func printOptionalHostWarning(out *ui.Output, target osutil.HostsTarget, action string, err error) bool {
	if target.Required {
		return false
	}
	out.Warningf(
		"Skipping optional %s hosts file during %s (%s): %v",
		target.Label,
		action,
		target.Path,
		humanHostsError(target, action, err),
	)
	return true
}

func formatHostsCommandError(target osutil.HostsTarget, action string, err error) error {
	humanErr := humanHostsError(target, action, err)
	return fmt.Errorf("%s hosts file %q: %w", action, target.Path, humanErr)
}

type hostsHumanError string

func (e hostsHumanError) Error() string {
	return string(e)
}

func humanHostsError(target osutil.HostsTarget, action string, err error) error {
	var conflictErr *envlocaltest.HostsConflictError
	switch {
	case errors.As(err, &conflictErr):
		return hostsHumanError("conflicting entries must be resolved manually: " + conflictErr.Error())
	case osutil.IsPermissionError(err):
		return hostsHumanError(hostsPermissionMessage(target, action))
	default:
		return err
	}
}

func hostsPermissionMessage(target osutil.HostsTarget, action string) string {
	switch target.Label {
	case "Windows":
		return fmt.Sprintf(
			"%s requires administrator privileges\nrerun in an elevated PowerShell or edit %s manually",
			action,
			target.Path,
		)
	default:
		return fmt.Sprintf(
			"%s requires elevated privileges\nrerun with sudo:\n  sudo %s env hosts %s",
			action,
			osutil.CurrentBinPath(),
			action,
		)
	}
}

// envLogsFlags holds parsed flags for the env logs command.
type envLogsFlags struct {
	runtime    string
	component  string
	follow     bool
	jsonOutput bool
}

func (c *EnvCommand) parseLogsFlags(args []string) (envLogsFlags, bool, error) {
	fs := flag.NewFlagSet("env logs", flag.ContinueOnError)
	var f envLogsFlags
	fs.StringVar(&f.runtime, "r", runtimeLocaltest, "Runtime to use")
	fs.StringVar(&f.runtime, "runtime", runtimeLocaltest, "Runtime to use")
	fs.StringVar(&f.component, "c", "", "Filter by component")
	fs.StringVar(&f.component, "component", "", "Filter by component")
	fs.BoolVar(&f.follow, "f", defaultLogFollow, "Follow log output")
	fs.BoolVar(&f.follow, "follow", defaultLogFollow, "Follow log output")
	fs.BoolVar(&f.jsonOutput, "json", false, "Output as newline-delimited JSON")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return f, true, nil
		}
		return f, false, fmt.Errorf("parsing flags: %w", err)
	}

	return f, false, nil
}

func (c *EnvCommand) runLogs(ctx context.Context, args []string) error {
	flags, helpShown, err := c.parseLogsFlags(args)
	if err != nil {
		return err
	}
	if helpShown {
		return nil
	}

	return c.withContainerClient(ctx, func(client container.ContainerClient) error {
		env, err := c.getEnv(flags.runtime, client)
		if err != nil {
			return err
		}

		if err := env.Logs(ctx, envtypes.LogsOptions{
			Component: flags.component,
			Follow:    flags.follow,
			JSON:      flags.jsonOutput,
		}); err != nil {
			return fmt.Errorf("env logs: %w", err)
		}
		return nil
	})
}

func silentOutput() *ui.Output {
	return ui.NewOutput(io.Discard, io.Discard, false)
}

func commandOutput(out *ui.Output, jsonOutput bool) *ui.Output {
	if jsonOutput {
		return silentOutput()
	}
	return out
}
