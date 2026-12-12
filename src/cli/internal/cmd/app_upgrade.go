package cmd

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"slices"
	"strings"

	appsvc "altinn.studio/studioctl/internal/cmd/app"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

var errAppUpgradeFailed = errors.New("upgrade failed")

func (c *AppCommand) runUpgrade(ctx context.Context, args []string) error {
	if len(args) > 0 && args[0] == "report" {
		return c.runUpgradeReport(ctx, args[1:])
	}
	flags, help, err := c.parseAppUpgradeFlags(args)
	if err != nil {
		return err
	}
	if help {
		c.out.Print(c.appUpgradeUsage())
		return nil
	}

	detection, err := c.service.ResolveTarget(ctx, flags.appPath)
	if err != nil {
		if errors.Is(err, repocontext.ErrAppNotFound) {
			return fmt.Errorf("%w: run from an app directory or use -p to specify path", ErrNoAppFound)
		}
		return fmt.Errorf("upgrade app: %w", err)
	}

	if flags.preview && detection.InStudioRepo {
		return fmt.Errorf("%w: preview requires a standalone app checkout", ErrInvalidFlagValue)
	}
	if ensureErr := c.server.ensure(ctx); ensureErr != nil {
		return startStudioctlServerError(ensureErr)
	}

	return c.executeUpgrade(ctx, flags, detection)
}

func (c *AppCommand) executeUpgrade(ctx context.Context, flags appUpgradeFlags, detection repocontext.Detection) error {
	upgrade := studioctlserver.AppUpgrade{
		Preview:                  flags.preview,
		OnProgress:               nil,
		ProjectFolder:            detection.AppRoot,
		StudioRoot:               "",
		Kind:                     flags.kind,
		ConvertPackageReferences: false,
		AllowDirty:               flags.allowDirty,
	}
	if flags.kind == appUpgradeKindV9 && detection.InStudioRepo {
		upgrade.ConvertPackageReferences = true
		upgrade.StudioRoot = detection.StudioRoot
	}

	var progress appsvc.UpgradeProgress
	if !flags.jsonOutput && flags.kind == appUpgradeKindV9 {
		progress = appsvc.NewUpgradeProgress(c.out)
		upgrade.OnProgress = progress.Update
	}
	result, err := c.server.client.UpgradeApp(ctx, upgrade)
	progress.Finish()
	if err != nil {
		return fmt.Errorf("upgrade app: %w", err)
	}
	if err := c.printUpgrade(flags, detection.AppRoot, result); err != nil {
		return err
	}
	if result.Failed() {
		return fmt.Errorf("%w with exit code %d", errAppUpgradeFailed, result.ExitCode)
	}
	return nil
}

// A request rejected before inspection (for example, a dirty checkout) has
// no report to revisit. Preserve the last run, including failures with evidence.
func shouldSaveUpgrade(report *studioctlserver.UpgradeReport) bool {
	return report != nil && (report.Outcome != "failed" || report.SourceDigest != "" ||
		len(report.Changes) > 0 || len(report.Findings) > 0)
}

func (c *AppCommand) printUpgrade(flags appUpgradeFlags, root string, result studioctlserver.AppUpgradeResult) error {
	saved := false
	if shouldSaveUpgrade(result.Report) {
		if err := c.service.StoreUpgrade(root, result); err != nil {
			c.out.Diagnostic(
				"Could not save the upgrade report. Details are available only in this output.",
				ui.CellStyleWarning,
			)
			c.out.Verbosef("%v", err)
		} else {
			saved = true
		}
	}
	if flags.jsonOutput {
		if !flags.preview {
			// Existing scripts expect the original object even when the server streams.
			result.Report = nil
			result.Steps = slices.Clone(result.Steps)
			for i := range result.Steps {
				result.Steps[i].Structured = false
			}
		}
		return printJSONOutput(c.out, "app upgrade", result)
	}
	appsvc.PrintUpgrade(c.out, result, flags.verbose || c.cfg.Verbose, saved)
	return nil
}

func (c *AppCommand) runUpgradeReport(ctx context.Context, args []string) error {
	fs := flag.NewFlagSet("app upgrade report", flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	var topic, path, runID string
	var asJSON bool
	fs.StringVar(&path, "p", "", "App directory path")
	fs.StringVar(&path, "path", "", "App directory path")
	fs.StringVar(&runID, "run", "", "Saved run ID")
	fs.BoolVar(&asJSON, "json", false, "Output as JSON")
	if len(args) > 0 && !strings.HasPrefix(args[0], "-") {
		topic, args = args[0], args[1:]
	}
	if err := fs.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			c.out.Print(c.appUpgradeUsage())
			return nil
		}
		return fmt.Errorf("parsing flags: %w", err)
	}
	if topic == "" && fs.NArg() == 1 {
		topic = fs.Arg(0)
	} else if fs.NArg() != 0 {
		return fmt.Errorf("%w: usage: %s", ErrInvalidFlagValue, c.appUpgradeReportUsageLine())
	}
	target, err := c.service.ResolveTarget(ctx, path)
	if err != nil {
		return fmt.Errorf("upgrade report: %w", err)
	}
	saved, err := c.service.LoadUpgrade(target.AppRoot, runID)
	if err != nil {
		return fmt.Errorf("upgrade report: %w", err)
	}
	saved, err = saved.ForTopic(topic)
	if err != nil {
		return fmt.Errorf("upgrade report: %w", err)
	}
	if asJSON {
		if saved.Stale(target.AppRoot) {
			c.out.Diagnostic(appsvc.StaleUpgradeWarning, ui.CellStyleWarning)
		}
		return printJSONOutput(c.out, "app upgrade report", saved.Report)
	}
	saved.Print(c.out, target.AppRoot, topic)
	return nil
}

type appUpgradeFlags struct {
	appPath    string
	kind       string
	preview    bool
	verbose    bool
	allowDirty bool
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
	fs.BoolVar(&flags.verbose, "v", false, "Include locations and steps")
	fs.BoolVar(&flags.verbose, "verbose", false, "Include locations and steps")
	fs.BoolVar(&flags.preview, "dry-run", false, "Preview the v9 upgrade")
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

	remaining := fs.Args()
	if flags.kind == "" && len(remaining) == 0 {
		flags.kind = appUpgradeKindV9
		return flags, false, nil
	}
	if flags.kind == "" && len(remaining) == 1 {
		flags.kind = remaining[0]
	} else if len(remaining) > 0 {
		return flags, false, fmt.Errorf("%w: usage: %s", ErrInvalidFlagValue, c.appUpgradeUsageLine())
	}
	if flags.preview && flags.kind != appUpgradeKindV9 {
		return flags, false, fmt.Errorf("%w: --dry-run is only available for v9", ErrInvalidFlagValue)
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
	return osutil.CurrentBin() + " app upgrade [frontend-v4|backend-v8|v9] [-p PATH] [--dry-run] [--allow-dirty] [--verbose] [--json]"
}

func (c *AppCommand) appUpgradeReportUsageLine() string {
	return osutil.CurrentBin() + " app upgrade report [topic] [-p PATH] [--run ID] [--json]"
}

func (c *AppCommand) appUpgradeUsage() string {
	return joinLines(
		"Usage: "+c.appUpgradeUsageLine(),
		"       "+c.appUpgradeReportUsageLine(),
		"",
		"Upgrades an Altinn app. Defaults to v9 when no kind is specified. Package references are converted to project references only for v9 apps inside an Altinn Studio repo.",
		"",
		"Report reads the last saved result for this checkout without starting an upgrade.",
		"",
		"Options:",
		"  -p, --path PATH             Specify app directory (overrides auto-detect)",
		"  --dry-run                   Preview v9 changes without editing or staging the app.",
		"  --run ID                    Open an earlier saved report for this checkout.",
		"  -v, --verbose               Include findings, locations and steps.",
		"  --allow-dirty               Allow updating when the repository contains modified or untracked files.",
		"  --json                      Output the upgrade result as JSON instead of the rendered report.",
		"  -h, --help                  Show this help",
	)
}
