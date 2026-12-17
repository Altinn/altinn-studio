package app

import (
	"fmt"
	"slices"
	"strings"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

const (
	upgradeManual    = "Manual"
	upgradeCompleted = "Completed"
)

func renderUpgradeReport(out *ui.Output, report *studioctlserver.AppUpgradeReport, verbose bool) {
	title, color := upgradeTitle(report)
	out.Println(upgradeStyle(out, ui.ColorStyle(color), title) + upgradeVersions(report))

	applied, staged := 0, 0
	for _, change := range report.Changes {
		if change.Applied {
			applied++
		}
		if change.Staged {
			staged++
		}
	}
	out.Println(upgradeFileStatus(report, applied, staged))
	renderFindings(out, report)
	if len(report.Changes) > 0 {
		renderFileChanges(out, report.Changes, applied, staged, verbose)
	}
	renderUpgradeNext(out, report, applied, staged)
}

func upgradeStyle(out *ui.Output, style ui.Style, text string) string {
	if out.IsTerminal() && ui.Colors() {
		return style.Render(text)
	}
	return text
}

func upgradeHeading(out *ui.Output, text string) {
	out.Println("")
	out.Println(upgradeStyle(out, ui.BoldStyle(), text))
}

func upgradeTitle(report *studioctlserver.AppUpgradeReport) (string, ui.Color) {
	switch report.Outcome {
	case upgradeCompleted:
		if report.DryRun {
			return "Preview ready", ui.ColorCyan
		}
		return "Upgrade complete", ui.ColorGreen
	case upgradeManual:
		if report.Retry {
			return "Upgrade blocked", ui.ColorYellow
		}
		return "Manual work required", ui.ColorYellow
	case "Refused":
		return "Upgrade refused", ui.ColorYellow
	case "Unsupported":
		return "Unsupported upgrade", ui.ColorYellow
	default:
		return "Upgrade failed", ui.ColorRed
	}
}

func upgradeVersions(report *studioctlserver.AppUpgradeReport) string {
	if report.SourceVersion == "" || report.TargetVersion == "" {
		if report.Kind == "" {
			return ""
		}
		return "  " + report.Kind
	}
	component := "App library"
	if report.Kind == "frontend-v4" {
		component = "App frontend"
	}
	versions := report.SourceVersion
	if report.SourceVersion != report.TargetVersion {
		versions += " → " + report.TargetVersion
	}
	return "  " + component + " " + versions
}

func fileCount(n int) string {
	if n == 1 {
		return "1 file"
	}
	return fmt.Sprintf("%d files", n)
}

func upgradeFileStatus(report *studioctlserver.AppUpgradeReport, applied, staged int) string {
	switch {
	case report.DryRun:
		return "Dry run · " + fileCount(len(report.Changes)) + " planned · No files changed"
	case applied == 0:
		return "No files changed"
	case applied < len(report.Changes):
		return fmt.Sprintf("%d of %s changed", applied, fileCount(len(report.Changes)))
	case report.Staged:
		return fileCount(applied) + " staged"
	case staged > 0:
		return fmt.Sprintf("%s changed · %d staged", fileCount(applied), staged)
	default:
		return fileCount(applied) + " changed · Not staged by studioctl"
	}
}

// Show the work that unblocks other migrations first, without listing every
// downstream migration waiting for the same fix.
func renderFindings(out *ui.Output, report *studioctlserver.AppUpgradeReport) {
	const (
		failures = "Errors"
		blockers = "Blocking issues"
		manual   = "Manual changes"
		warnings = "Warnings"
	)
	groups := make(map[string][]studioctlserver.AppUpgradeFinding)
	for _, finding := range report.Findings {
		heading := manual
		switch {
		case finding.Kind == "Failed":
			heading = failures
		case finding.Kind == "Warning":
			heading = warnings
		case slices.Contains(report.BlockedBy, finding.StepID):
			heading = blockers
		}
		groups[heading] = append(groups[heading], finding)
	}
	for _, heading := range []string{failures, blockers, manual, warnings} {
		if len(groups[heading]) > 0 {
			upgradeHeading(out, heading)
			for _, item := range groups[heading] {
				renderFinding(out, item)
			}
		}
	}
}

func renderFinding(out *ui.Output, item studioctlserver.AppUpgradeFinding) {
	var locations []string
	for _, at := range item.Evidence {
		location := at.Path
		if at.Line != nil && *at.Line > 0 {
			location += fmt.Sprintf(":%d", *at.Line)
		}
		if !strings.Contains(item.Message, location) && !slices.Contains(locations, location) {
			locations = append(locations, location)
		}
	}
	// Wrap prose at word boundaries, keeping preformatted diagnostics intact.
	prefix := "  • "
	width, _, terminal := out.TerminalSize()
	for _, line := range splitByNewLines(item.Message) {
		if terminal && !strings.HasPrefix(line, " ") {
			for ui.DisplayWidth(prefix+line) > width {
				cut := strings.LastIndexByte(line[:min(len(line), max(0, width-len(prefix)))], ' ')
				if cut <= 0 {
					break
				}
				out.Println(prefix + line[:cut])
				line, prefix = line[cut+1:], "    "
			}
		}
		out.Println(prefix + line)
		prefix = "    "
	}
	if len(locations) > 0 {
		out.Println("    " + upgradeStyle(out, ui.ColorStyle(ui.ColorCyan), strings.Join(locations, ", ")))
	}
}

func renderFileChanges(out *ui.Output, changes []studioctlserver.AppUpgradeChange, applied, staged int, verbose bool) {
	heading := "Files"
	if applied == 0 {
		heading = "Planned files"
	}
	upgradeHeading(out, heading)
	const maxFiles = 8
	for i, change := range changes {
		if !verbose && i == maxFiles {
			out.Printlnf("  … and %s (use --verbose for all paths)", fileCount(len(changes)-i))
			break
		}
		op := "M"
		switch change.Operation {
		case "Create":
			op = "A"
		case "Delete":
			op = "D"
		}
		if applied > 0 && !change.Applied {
			op = "planned " + op
		} else if staged > 0 && !change.Staged {
			op = "unstaged " + op
		}
		detail := strings.Join(change.Steps, ", ")
		out.Println("  " + op + "  " + change.Path + upgradeStyle(out, ui.ColorStyle(ui.ColorGray), "  "+detail))
	}
}

func renderUpgradeNext(out *ui.Output, report *studioctlserver.AppUpgradeReport, applied, staged int) {
	var next []string
	if staged > 0 || report.Staged {
		next = append(next, "Review staged changes    git diff --cached")
	}
	if applied > staged && !report.Staged {
		next = append(next, "Review local changes     git status")
	}
	command := "studioctl app upgrade " + report.Kind
	switch {
	case report.Retry:
		if report.DryRun {
			command += " --dry-run"
		}
		next = append(next, "Resolve blockers and retry from a clean working tree.", command)
	case report.DryRun && len(report.Changes) > 0 && (report.Outcome == upgradeCompleted || report.Outcome == upgradeManual):
		next = append(next, "Run again without --dry-run to apply the changes.")
	case applied > 0 && report.Outcome == upgradeCompleted:
		next = append(next, "Build the app            dotnet build App/App.csproj")
	}
	if len(next) > 0 {
		upgradeHeading(out, "Next · from the app directory")
		for _, line := range next {
			out.Println("  " + line)
		}
	}
}
