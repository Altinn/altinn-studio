package app

import (
	"cmp"
	"fmt"
	"slices"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// StaleUpgradeWarning describes a mismatch between a saved run and the checkout.
const StaleUpgradeWarning = "Files have changed since this run. Locations may be stale."

// The full live view has both the original diagnostics and finding evidence.
// An offline report can include only their persisted summaries and locations.
type reportView int

const (
	blockedStatus = "blocked"
	manualStatus  = "manual"
	failedStatus  = "failed"
)

const (
	compact reportView = iota
	detailed
	offline
)

// Print renders a saved report without consulting the upgrade server.
func (s SavedUpgrade) Print(out *ui.Output, checkout string, topic string) {
	out.Printlnf("Saved %s  ·  %s", s.SavedAt.Format(time.RFC3339), s.Report.RunID)
	if s.Report.EngineVersion != "" {
		out.Printlnf("Upgrade engine %s", s.Report.EngineVersion)
	}
	if s.Stale(checkout) {
		out.Println(out.Styled(StaleUpgradeWarning, ui.CellStyleWarning))
	}
	printUpgradeSummary(out, s.Report, offline)
	if topic == "" {
		printChanges(out, s.Report)
	}
	if s.HasLegacyDiagnostics && (topic == "" || strings.EqualFold(topic, "Other")) {
		out.Println(
			out.Styled("Some diagnostics were only available in the original command output.", ui.CellStyleWarning),
		)
	}
}

// PrintUpgrade renders the authoritative v9 findings and any remaining diagnostics.
// If saving failed, show all the evidence here while it is still available.
func PrintUpgrade(out *ui.Output, result studioctlserver.AppUpgradeResult, verbose, saved bool) {
	if result.Report == nil {
		printUpgradeOutput(out, result)
		printUpgradeVerdict(out, result.ExitCode)
		return
	}
	view := compact
	if verbose || !saved {
		view = detailed
	}
	printUpgradeSummary(out, result.Report, view)
	renderRemainingSteps(out, result.Steps, verbose)
	printUpgradeOutput(out, result)
	if view == detailed {
		printChanges(out, result.Report)
	}
	if saved {
		out.Printlnf(
			"\n%s  %s app upgrade report [topic]",
			out.Styled("Details", ui.CellStyleInfo),
			osutil.CurrentBin(),
		)
		out.Printlnf("Run ID   %s", result.Report.RunID)
	}
}

func fileCount(n int) string {
	if n == 1 {
		return "1 file"
	}
	return fmt.Sprintf("%d files", n)
}

func printUpgradeSummary(out *ui.Output, report *studioctlserver.UpgradeReport, view reportView) {
	target := report.Kind
	if report.Target != "" && report.Target != target {
		target += " (" + report.Target + ")"
	}
	verb := " upgrade"
	if report.Preview() {
		verb = " preview"
	}
	verdict, style := upgradeVerdict(report)
	out.Printlnf("%s  ·  %s", out.Styled(target+verb, ui.CellStyleBold), out.Styled(verdict, style))
	printChangeCounts(out, report)
	printChecks(out, report.Checks, view)
	if view != compact && hasLineNumbers(report.Findings) {
		out.Println("Line numbers refer to the files at the time of analysis.")
	}
	printFindings(out, report.Findings, view)
}

func upgradeVerdict(report *studioctlserver.UpgradeReport) (string, ui.CellStyle) {
	if report.Outcome == manualStatus {
		for _, check := range report.Checks {
			if check.Name == "migration" && check.Status == blockedStatus {
				return "blocked · manual follow-up required", ui.CellStyleAction
			}
		}
		return "manual follow-up required", ui.CellStyleAction
	}
	if report.Outcome == "completed" {
		return report.Outcome, ui.CellStyleSuccess
	}
	return report.Outcome, ui.CellStyleError
}

func printChangeCounts(out *ui.Output, report *studioctlserver.UpgradeReport) {
	if report.Preview() {
		out.Printlnf("Would change %s  ·  Checkout unchanged", fileCount(len(report.Changes)))
		return
	}
	applied, staged := 0, 0
	for _, change := range report.Changes {
		if change.Applied {
			applied++
		}
		if change.Staged {
			staged++
		}
	}
	if applied < len(report.Changes) {
		out.Printlnf("%d of %s changed  ·  %d staged", applied, fileCount(len(report.Changes)), staged)
		return
	}
	out.Printlnf("%s changed  ·  %d staged", fileCount(applied), staged)
}

func printChecks(out *ui.Output, checks []studioctlserver.UpgradeCheck, view reportView) {
	if len(checks) == 0 {
		return
	}
	labels := make([]string, 0, len(checks))
	for _, check := range checks {
		style := ui.CellStyleDefault
		switch check.Status {
		case "passed":
			style = ui.CellStyleSuccess
		case blockedStatus, failedStatus:
			style = ui.CellStyleError
		case "unavailable":
			style = ui.CellStyleWarning
		case "not run":
			style = ui.CellStyleDim
		}
		label := check.Name + " " + out.Styled(check.Status, style)
		if len(check.BlockedRules) > 0 {
			label += fmt.Sprintf(" (%d rules)", len(check.BlockedRules))
		}
		if check.BlockedBy != "" {
			label += " by " + check.BlockedBy
		} else if check.Reason != "" {
			label += " (" + check.Reason + ")"
		}
		labels = append(labels, label)
	}
	out.Println(strings.Join(labels, "  ·  "))
	if view != compact {
		for _, check := range checks {
			if len(check.BlockedRules) > 0 {
				out.Println("  Blocked by " + check.BlockedBy + "  " + strings.Join(check.BlockedRules, ", "))
			}
		}
	}
}

func hasLineNumbers(findings []studioctlserver.UpgradeFinding) bool {
	for _, finding := range findings {
		for _, item := range finding.Evidence {
			if item.Line > 0 {
				return true
			}
		}
	}
	return false
}

type findingGroup struct {
	label string
	order int
	style ui.CellStyle
}

func findingSection(severity string) findingGroup {
	switch severity {
	case "error":
		return findingGroup{"Errors", 0, ui.CellStyleError}
	case manualStatus:
		return findingGroup{"Needs attention", 1, ui.CellStyleAction}
	case "info":
		const summaryOrder = 3
		return findingGroup{"Summary", summaryOrder, ui.CellStyleSuccess}
	default:
		return findingGroup{"Review", 2, ui.CellStyleWarning}
	}
}

func topicName(topic string) string {
	switch topic {
	case "metadata":
		return "Metadata"
	case "project":
		return "Project"
	default:
		return topic
	}
}

func printFindings(out *ui.Output, findings []studioctlserver.UpgradeFinding, view reportView) {
	sorted := slices.Clone(findings)
	slices.SortStableFunc(sorted, func(a, b studioctlserver.UpgradeFinding) int {
		ai, bi := findingSection(a.Severity), findingSection(b.Severity)
		return cmp.Or(
			cmp.Compare(ai.order, bi.order),
			cmp.Compare(a.Topic, b.Topic),
			cmp.Compare(a.ActionID, b.ActionID),
			cmp.Compare(a.Subject, b.Subject),
		)
	})
	previous, topic := "", ""
	for _, finding := range sorted {
		if view != offline && strings.HasPrefix(finding.Code, "legacy.") {
			continue
		}
		section := findingSection(finding.Severity)
		if section.label != previous {
			out.Println("\n" + out.Styled(section.label, section.style))
			previous, topic = section.label, ""
		}
		name := topicName(finding.Topic)
		label := out.Styled(name, ui.CellStyleBold)
		if topic == finding.Topic {
			label = strings.Repeat(" ", ui.DisplayWidth(name))
		}
		topic = finding.Topic
		title, guidance := findingText(finding)
		if finding.Subject != "" && !strings.Contains(title, finding.Subject) {
			title += " (" + finding.Subject + ")"
		}
		if len(finding.Evidence) > 0 && finding.Severity != "info" {
			title += fmt.Sprintf("  ·  %d location", len(finding.Evidence))
			if len(finding.Evidence) > 1 {
				title += "s"
			}
		}
		out.Printlnf("  %s  %s", label, title)
		if view != compact {
			printEvidence(out, finding, title, guidance)
		}
	}
}

func printEvidence(out *ui.Output, finding studioctlserver.UpgradeFinding, title, guidance string) {
	if guidance != "" && guidance != title {
		out.Println("    " + guidance)
	}
	for _, item := range finding.Evidence {
		out.Println("    " + evidenceLabel(item))
	}
}

func evidenceLabel(item studioctlserver.UpgradeEvidence) string {
	location := item.Path
	if item.Line > 0 {
		location += fmt.Sprintf(":%d", item.Line)
	}
	switch {
	case item.PackageTarget != nil:
		target := item.PackageTarget
		if target.SourceVersion != "" {
			location += "  " + target.PackageID + "  " + target.SourceVersion
		} else {
			location += fmt.Sprintf(
				"  %s  v%d (minimum %s)",
				target.PackageID,
				target.MajorVersion,
				target.MinimumVersion,
			)
		}
		if target.ExitCode != nil {
			location += fmt.Sprintf("  ·  exit %d", *target.ExitCode)
		}
	case item.Binding != nil:
		location += "  " + bindingLabel(item.Binding)
	case item.Layout != nil:
		location += "  " + layoutLabel(item.Layout)
	case item.Symbol != "":
		location += "  " + item.Symbol
	}
	return location
}

func printChanges(out *ui.Output, report *studioctlserver.UpgradeReport) {
	if len(report.Changes) == 0 {
		return
	}
	out.Println("\n" + out.Styled("Files", ui.CellStyleBold))
	for _, change := range report.Changes {
		state := ""
		switch {
		case change.Staged:
			state = " (staged)"
		case change.Applied:
			state = " (applied)"
		case !report.Preview():
			state = out.Styled(" (not applied)", ui.CellStyleWarning)
		}
		if len(change.Owners) > 0 {
			state += "  " + out.Styled(strings.Join(change.Owners, ", "), ui.CellStyleDim)
		}
		out.Printlnf("  %-7s  %s%s", change.Operation, change.Path, state)
	}
}
