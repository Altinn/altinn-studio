package cmd

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"strconv"
	"strings"

	doctorsvc "altinn.studio/studioctl/internal/cmd/doctor"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/containerclient"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

const (
	doctorKeyWidth = 14
	unknownValue   = "unknown"
	notFoundValue  = "not found"
)

// DoctorCommand implements the 'doctor' subcommand.
type DoctorCommand struct {
	cfg             *config.Config
	out             *ui.Output
	containerClient containerclient.Connect
}

// NewDoctorCommand creates a new doctor command.
func NewDoctorCommand(cfg *config.Config, out *ui.Output, containerClient containerclient.Connect) *DoctorCommand {
	return &DoctorCommand{cfg: cfg, out: out, containerClient: containerClient}
}

// Name returns the command name.
func (c *DoctorCommand) Name() string { return "doctor" }

// Synopsis returns a short description.
func (c *DoctorCommand) Synopsis() string { return "Diagnose environment and configuration" }

// Usage returns the full help text.
func (c *DoctorCommand) Usage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s doctor [options]", osutil.CurrentBin()),
		"",
		"Diagnose the development environment and show any issues.",
		"Inside an app, check the .NET SDK the app needs: the version its global.json",
		"asks for, or the SDK for its target framework.",
		"",
		"Options:",
		"  --json         Output as JSON",
		"  -h             Show this help",
	)
}

// Run executes the command.
func (c *DoctorCommand) Run(ctx context.Context, args []string) error {
	fs := flag.NewFlagSet("doctor", flag.ContinueOnError)
	var jsonOutput bool
	fs.BoolVar(&jsonOutput, "json", false, "Output as JSON")

	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			c.out.Print(c.Usage())
			return nil
		}
		return fmt.Errorf("parsing flags: %w", err)
	}

	service := doctorsvc.New(c.cfg, c.out.Verbosef, c.containerClient)
	report := service.BuildReport(ctx)
	issues := service.HasIssues(report)

	if jsonOutput {
		payload, err := json.Marshal(map[string]any{
			"hasIssues":     issues,
			"cli":           report.CLI,
			"system":        report.System,
			"prerequisites": report.Prerequisites,
			"auth":          report.Auth,
			"app":           report.App,
			"disk":          report.Disk,
			"localtestEnv":  report.LocaltestEnv,
		})
		if err != nil {
			return fmt.Errorf("marshal doctor json: %w", err)
		}
		c.out.Println(string(payload))
		return nil
	}

	c.renderDoctorText(report)
	if issues {
		c.out.Warning("Some issues were found. See above for details.")
		return nil
	}

	c.out.Success("All checks passed!")
	return nil
}

func (c *DoctorCommand) renderDoctorText(report doctorsvc.Report) {
	c.out.Printlnf("%s doctor", osutil.CurrentBin())
	c.out.Println("")

	table := newDoctorTable()
	c.renderDoctorCLISection(table, report.CLI)
	c.renderDoctorSystemSection(table, report.System)
	c.renderDoctorPrerequisitesSection(table, report.Prerequisites)
	c.renderDoctorAuthSection(table, report.Auth)
	c.renderDoctorDiskSection(table, report.Disk)
	c.renderDoctorDiskUsageSection(table, report.Disk)
	c.renderDoctorLocaltestEnvSection(table, report.LocaltestEnv)
	c.renderDoctorAppSection(table, report.App)
	c.out.RenderTable(table)
}

func newDoctorTable() *ui.Table {
	return ui.NewTable(
		ui.NewColumn("").WithWidth(1),
		ui.NewColumn("").WithMinWidth(doctorKeyWidth).WithStyle(ui.CellStyleDim),
		ui.NewColumn(""),
	).Indent(2).Gaps(1, 2)
}

func doctorKeyValue(table *ui.Table, key, value string) {
	table.Row(ui.Empty(), ui.Text(key), ui.Text(value))
}

func doctorKeyValueStatus(table *ui.Table, ok bool, key, value string) {
	table.Row(ui.Status(ok), ui.Text(key), ui.Text(value))
}

func (c *DoctorCommand) renderDoctorCLISection(table *ui.Table, cli *doctorsvc.CLI) {
	table.Section(osutil.CurrentBin())
	defer table.Spacer()

	if cli == nil {
		doctorKeyValue(table, "Version", unknownValue)
	} else {
		doctorKeyValue(table, "Version", cli.Version)
	}
}

func (c *DoctorCommand) renderDoctorSystemSection(table *ui.Table, system *doctorsvc.System) {
	table.Section("System")
	defer table.Spacer()

	if system == nil {
		doctorKeyValue(table, "Status", unknownValue)
		return
	}

	doctorKeyValue(table, "OS", system.OS)
	doctorKeyValue(table, "Architecture", system.Architecture)
	if system.OSName != "" {
		doctorKeyValue(table, "OS Name", system.OSName)
	}
	if system.OSVersion != "" {
		doctorKeyValue(table, "OS Version", system.OSVersion)
	}
	doctorKeyValue(table, "Terminal", system.Terminal)

	colorStatus := "disabled"
	if system.ColorEnabled {
		colorStatus = "enabled"
	}
	doctorKeyValue(table, "Color", colorStatus)

	ttyStatus := "no"
	if system.TTY {
		ttyStatus = "yes"
	}
	doctorKeyValue(table, "TTY", ttyStatus)
}

func (c *DoctorCommand) renderDoctorPrerequisitesSection(table *ui.Table, prerequisites *doctorsvc.Prerequisites) {
	table.Section("Prerequisites")
	defer table.Spacer()

	if prerequisites == nil {
		doctorKeyValueStatus(table, false, "Status", "unknown")
		return
	}

	c.renderDoctorDotnetPrerequisite(table, prerequisites)

	containerValue := prerequisites.ContainerValue
	if containerValue == "" {
		containerValue = unknownValue
	}
	if prerequisites.Container.OK {
		doctorKeyValueStatus(table, true, "Container", containerValue)
	} else {
		msg := notFoundValue
		if containerValue != unknownValue {
			msg = containerValue
		}
		doctorKeyValueStatus(table, false, "Container", msg)
		if prerequisites.Container.Error != "" {
			doctorKeyValue(table, "Error", prerequisites.Container.Error)
		}
	}
	if prerequisites.ContainerResolved != "" {
		doctorKeyValue(table, "Resolved", prerequisites.ContainerResolved)
	}
	if prerequisites.ContainerClient != "" {
		doctorKeyValue(table, "Client", prerequisites.ContainerClient)
	}
	if prerequisites.ContainerServer != "" {
		doctorKeyValue(table, "Server", prerequisites.ContainerServer)
	}
	if tools := doctorContainerToolsLabel(prerequisites.ContainerTools); tools != "" {
		doctorKeyValue(table, "Tools", tools)
	}
	if prerequisites.ContainerHost != "" {
		doctorKeyValue(table, "DOCKER_HOST", prerequisites.ContainerHost)
	}

	c.renderDoctorWindowsPrerequisite(table, prerequisites)
}

// renderDoctorDotnetPrerequisite states the SDK dotnet selects. Inside an app it states what the app needs next to
// it. Outside one, or where doctor cannot tell which framework the app targets, it names the SDK each app version
// needs instead.
func (c *DoctorCommand) renderDoctorDotnetPrerequisite(table *ui.Table, prerequisites *doctorsvc.Prerequisites) {
	requirement := prerequisites.DotnetRequirement
	if requirement != nil && requirement.TargetFramework != "" {
		doctorKeyValueStatus(table, prerequisites.Dotnet.OK, ".NET SDK", doctorAppDotnetValue(prerequisites))
		return
	}

	value := prerequisites.DotnetValue
	switch {
	case prerequisites.Dotnet.OK && requirement != nil && requirement.TargetFrameworkUnknown != "":
		value += " (app's target framework unknown: " + requirement.TargetFrameworkUnknown + ")"
	case prerequisites.Dotnet.OK:
	case value == "":
		value = doctorDotnetMissingValue(prerequisites)
	case errors.Is(prerequisites.DotnetErr, doctorsvc.ErrDotnetTargetFrameworkUnknown) && requirement != nil:
		value = "WARN: " + value + ", app's target framework unknown: " + requirement.TargetFrameworkUnknown
	default:
		value += " (" + doctorsvc.DotnetSDKForV8Apps + "+ required)"
	}
	doctorKeyValueStatus(table, prerequisites.Dotnet.OK, ".NET SDK", value)
	table.Row(ui.Empty(), ui.Empty(), ui.Dim(
		"v8 apps need "+doctorsvc.DotnetSDKForV8Apps+"+, v9 apps need "+doctorsvc.DotnetSDKForV9Apps+"+",
	))
}

// doctorDotnetMissingValue says why there is no SDK version to show.
func doctorDotnetMissingValue(prerequisites *doctorsvc.Prerequisites) string {
	err := prerequisites.DotnetErr
	requirement := prerequisites.DotnetRequirement
	switch {
	case errors.Is(err, doctorsvc.ErrDotnetSDKPaths):
		return "not checked: global.json selects SDKs from sdk.paths"
	case errors.Is(err, doctorsvc.ErrDotnetGlobalJSONUnreadable):
		return "not checked: could not read global.json"
	case errors.Is(err, doctorsvc.ErrDotnetNoGlobalJSONMatch) && requirement != nil:
		return "none matches global.json (" + requirement.SDKVersion + ", rollForward " + requirement.RollForward + ")"
	case err == nil, errors.Is(err, doctorsvc.ErrDotnetNotFound):
		return notFoundValue
	default:
		return "dotnet --version failed"
	}
}

// doctorAppDotnetValue states the SDK dotnet selects for an app whose target framework doctor knows.
func doctorAppDotnetValue(prerequisites *doctorsvc.Prerequisites) string {
	requirement := prerequisites.DotnetRequirement
	need := "app targets " + requirement.TargetFramework
	if !prerequisites.Dotnet.OK {
		need += ", needs " + requirement.MinimumSDK + "+"
	}

	value := prerequisites.DotnetValue
	switch {
	case value == "":
		if value = doctorDotnetMissingValue(prerequisites); value != notFoundValue {
			return value
		}
	case !prerequisites.Dotnet.OK && requirement.SDKVersion != "":
		value += " from global.json"
	}
	return value + " (" + need + ")"
}

func doctorContainerToolsLabel(tools []doctorsvc.ContainerTool) string {
	if len(tools) == 0 {
		return ""
	}

	parts := make([]string, 0, len(tools))
	for _, tool := range tools {
		if tool.Version != "" {
			parts = append(parts, tool.Name+" ("+tool.Version+")")
			continue
		}
		parts = append(parts, tool.Name)
	}
	return strings.Join(parts, ", ")
}

func (c *DoctorCommand) renderDoctorWindowsPrerequisite(table *ui.Table, prerequisites *doctorsvc.Prerequisites) {
	if prerequisites.Windows == nil {
		return
	}

	windowsValue := prerequisites.WindowsValue
	if windowsValue == "" {
		windowsValue = unknownValue
	}
	if prerequisites.Windows.OK {
		doctorKeyValueStatus(table, true, "Windows", windowsValue)
		return
	}

	msg := windowsValue
	if windowsValue != unknownValue {
		msg += " (1803+ required for Unix Domain Sockets)"
	}
	doctorKeyValueStatus(table, false, "Windows", msg)
}

func (c *DoctorCommand) renderDoctorAuthSection(table *ui.Table, authJSON *doctorsvc.Auth) {
	table.Section("Auth")
	defer table.Spacer()

	if authJSON == nil {
		doctorKeyValue(table, "Status", unknownValue)
		return
	}
	if authJSON.Error != "" {
		doctorKeyValue(table, "Status", authJSON.Error)
		return
	}
	if !authJSON.LoggedIn {
		doctorKeyValue(table, "Status", "not logged in")
		return
	}

	doctorKeyValue(table, "Status", "logged in ("+strconv.Itoa(len(authJSON.Environments))+" env)")
	for _, env := range authJSON.Environments {
		doctorKeyValue(table, env.Env, env.Username+" @ "+env.Host)
	}
}

func (c *DoctorCommand) renderDoctorDiskSection(table *ui.Table, disk *doctorsvc.Disk) {
	table.Section("Disk")
	defer table.Spacer()

	if disk == nil {
		doctorKeyValue(table, "Status", unknownValue)
		return
	}

	for _, check := range disk.Checks {
		label := doctorDiskCheckLabel(check.ID)
		value := check.Message

		switch check.Level {
		case "ok":
			doctorKeyValueStatus(table, true, label, value)
		case "info":
			doctorKeyValue(table, label, value)
		case "warn":
			doctorKeyValueStatus(table, false, label, "WARN: "+value)
			c.verboseDoctorDiskCheckPath(label, check.Path)
		case "error":
			doctorKeyValueStatus(table, false, label, "ERROR: "+value)
			c.verboseDoctorDiskCheckPath(label, check.Path)
		default:
			doctorKeyValue(table, label, value)
		}
	}
}

// verboseDoctorDiskCheckPath names the path a failing check is about, with -v only: studioctl manages
// these files, so the text output leaves them out, and `doctor --json` always has them.
func (c *DoctorCommand) verboseDoctorDiskCheckPath(label, path string) {
	if path != "" {
		c.out.Verbosef("Disk %s: %s", label, path)
	}
}

func doctorDiskCheckLabel(id string) string {
	switch id {
	case doctorsvc.DiskCheckHome:
		return "Home"
	case doctorsvc.DiskCheckSockets:
		return "Sockets"
	case doctorsvc.DiskCheckLogs:
		return "Logs"
	case doctorsvc.DiskCheckData:
		return "Data"
	case doctorsvc.DiskCheckBin:
		return "Binaries"
	case doctorsvc.DiskCheckCredentials:
		return "Credentials"
	case doctorsvc.DiskCheckServerBinary:
		return "Server binary"
	case doctorsvc.DiskCheckServerState:
		return "Server state"
	case doctorsvc.DiskCheckMaskinportenClient:
		return "Maskinporten"
	default:
		return id
	}
}

// renderDoctorDiskUsageSection states sizes only. Localtest data names `env reset`, the command that
// deletes it, unless there is none: an unknown size can come from data a container wrote, which the
// command clears all the same. The other areas have no command that shrinks them.
func (c *DoctorCommand) renderDoctorDiskUsageSection(table *ui.Table, disk *doctorsvc.Disk) {
	if disk == nil || len(disk.Usage) == 0 {
		return
	}

	table.Section("Disk usage")
	defer table.Spacer()

	for _, usage := range disk.Usage {
		value := unknownValue
		if usage.Bytes != nil {
			value = formatBytes(*usage.Bytes)
		}
		doctorKeyValue(table, doctorDiskUsageLabel(usage.ID), value)

		empty := usage.Bytes != nil && *usage.Bytes == 0
		if usage.ID == doctorsvc.DiskUsageLocaltestData && !empty {
			table.Row(ui.Empty(), ui.Empty(), ui.Dim("cleared by '"+osutil.CurrentBin()+" env reset'"))
		}
	}
}

func doctorDiskUsageLabel(id string) string {
	switch id {
	case doctorsvc.DiskUsageLogs:
		return "Logs"
	case doctorsvc.DiskUsageLocaltestData:
		return "Localtest data"
	case doctorsvc.DiskUsageServer:
		return "Server"
	case doctorsvc.DiskUsageTotal:
		return "Total"
	default:
		return id
	}
}

func (c *DoctorCommand) renderDoctorLocaltestEnvSection(
	table *ui.Table,
	localtestEnv *envlocaltest.DiagnosticReport,
) {
	table.Section("Env - localtest")
	defer table.Spacer()

	if localtestEnv == nil {
		doctorKeyValue(table, "Status", unknownValue)
		return
	}

	for _, service := range localtestEnv.Services {
		table.Row(ui.Empty(), ui.Text(service.Name), ui.Empty())
		for _, check := range service.Checks {
			value := check.Message
			if check.URL != "" {
				value += " (" + check.URL + ")"
			}
			showHostsHint := check.Label == "DNS:" && check.Level == envlocaltest.DiagnosticLevelError

			label := "  " + check.Label
			switch check.Level {
			case envlocaltest.DiagnosticLevelOK:
				doctorKeyValueStatus(table, true, label, value)
			case envlocaltest.DiagnosticLevelInfo:
				doctorKeyValue(table, label, value)
			case envlocaltest.DiagnosticLevelWarn:
				doctorKeyValueStatus(table, false, label, "WARN: "+value)
			case envlocaltest.DiagnosticLevelError:
				doctorKeyValueStatus(table, false, label, "ERROR: "+value)
			default:
				doctorKeyValue(table, label, value)
			}
			if showHostsHint {
				table.Row(ui.Empty(), ui.Empty(), ui.Dim("run '"+osutil.CurrentBin()+" env hosts add'"))
			}
		}
	}
}

func (c *DoctorCommand) renderDoctorAppSection(table *ui.Table, app *doctorsvc.App) {
	table.Section("App")
	defer table.Spacer()

	if app == nil {
		doctorKeyValueStatus(table, false, "App", unknownValue)
		return
	}
	if app.Error != "" {
		doctorKeyValueStatus(table, false, "App", "error: "+app.Error)
		return
	}
	if !app.Found {
		doctorKeyValue(table, "App", "not detected in current directory")
		return
	}

	doctorKeyValue(table, "App found", app.Path)
	doctorKeyValue(table, "Detected via", app.DetectedVia)
}
