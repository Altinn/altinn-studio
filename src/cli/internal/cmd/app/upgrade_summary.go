package app

import (
	"cmp"
	"errors"
	"fmt"
	"slices"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

var errTopicMissing = errors.New("no findings for this topic")

// SelectTopic narrows a copy of the report to one topic, including all of its
// actions and locations. The outcome and file counts still describe the run.
func (s *SavedUpgrade) SelectTopic(topic string) error {
	if topic == "" {
		return nil
	}
	report := *s.Report
	report.Findings = nil
	for _, f := range s.Report.Findings {
		if strings.EqualFold(f.Topic, topic) {
			report.Findings = append(report.Findings, f)
		}
	}
	if len(report.Findings) == 0 {
		return fmt.Errorf("%w: %s", errTopicMissing, topic)
	}
	s.Report = &report
	return nil
}

// Print renders a saved report without consulting the upgrade server.
func (s *SavedUpgrade) Print(out *ui.Output, checkout string, topic string) {
	out.Printlnf("Saved %s  ·  %s", s.SavedAt.Format(time.RFC3339), s.Report.RunID)
	if s.Report.EngineVersion != "" {
		out.Printlnf("Upgrade engine %s", s.Report.EngineVersion)
	}
	if s.Stale(checkout) {
		out.Println("Files have changed since this run. Locations may be stale.")
	}
	printUpgradeSummary(out, s.Report, true, false)
	if topic == "" {
		printChanges(out, s.Report.Changes)
	}
	if s.HasLegacyDiagnostics {
		out.Println("Some diagnostics were only available in the original command output.")
	}
}

// PrintUpgrade renders the compact report or the legacy table on older servers.
// If saving failed, show all the evidence here while it is still available.
func PrintUpgrade(out *ui.Output, result studioctlserver.AppUpgradeResult, verbose, saved bool) {
	if result.Report == nil {
		PrintUpgradeResult(out, result)
		return
	}
	printUpgradeSummary(out, result.Report, verbose || !saved, true)
	renderRemainingSteps(out, result.Steps, verbose)
	if result.Output != "" {
		out.Print(result.Output)
	}
	if result.Error != "" {
		out.Error(result.Error)
	}
	if verbose || !saved {
		printChanges(out, result.Report.Changes)
	}
	if saved {
		out.Printlnf("\nDetails  %s app upgrade report [topic]", osutil.CurrentBin())
		out.Printlnf("Run ID   %s", result.Report.RunID)
	}
}

func heading(out *ui.Output, text string) {
	if out.IsTerminal() && ui.Colors() {
		text = ui.BoldStyle().Render(text)
	}
	out.Println(text)
}

func fileCount(n int) string {
	if n == 1 {
		return "1 file"
	}
	return fmt.Sprintf("%d files", n)
}

func printUpgradeSummary(out *ui.Output, report *studioctlserver.UpgradeReport, detail, live bool) {
	target := report.Kind
	if report.Target != "" && report.Target != target {
		target += " (" + report.Target + ")"
	}
	verdict := report.Outcome
	if verdict == "manual" {
		verdict = "manual follow-up required"
	}
	if report.Mode == "preview" {
		target += " preview"
	} else {
		target += " upgrade"
	}
	heading(out, target+"  ·  "+verdict)
	applied, staged := 0, 0
	for _, change := range report.Changes {
		if change.Applied {
			applied++
		}
		if change.Staged {
			staged++
		}
	}
	if report.Mode == "preview" {
		out.Printlnf("Would change %s  ·  Checkout unchanged", fileCount(len(report.Changes)))
	} else {
		out.Printlnf("%s changed  ·  %d staged", fileCount(applied), staged)
	}
	checks := make([]string, 0, len(report.Checks))
	for _, check := range report.Checks {
		summary := check.Name + " " + check.Status
		if check.Reason != "" {
			summary += " (" + check.Reason + ")"
		}
		checks = append(checks, summary)
	}
	if len(checks) > 0 {
		out.Println(strings.Join(checks, "  ·  "))
	}
	if detail && hasLineNumbers(report.Findings) {
		out.Println("Line numbers refer to the files at the time of analysis.")
	}
	printFindings(out, report.Findings, detail, live)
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

func findingSection(severity string) (int, string) {
	switch severity {
	case "error":
		return 0, "Errors"
	case "manual":
		return 1, "Needs attention"
	case "info":
		const summaryOrder = 3
		return summaryOrder, "Summary"
	default:
		return 2, "Review"
	}
}

func printFindings(out *ui.Output, findings []studioctlserver.UpgradeFinding, detail, live bool) {
	sorted := slices.Clone(findings)
	slices.SortStableFunc(sorted, func(a, b studioctlserver.UpgradeFinding) int {
		ai, _ := findingSection(a.Severity)
		bi, _ := findingSection(b.Severity)
		return cmp.Or(
			cmp.Compare(ai, bi),
			cmp.Compare(a.Topic, b.Topic),
			cmp.Compare(a.ActionID, b.ActionID),
			cmp.Compare(a.Subject, b.Subject),
		)
	})
	previous, topic := "", ""
	for _, finding := range sorted {
		if live && strings.HasPrefix(finding.Code, "legacy.") {
			continue
		}
		_, section := findingSection(finding.Severity)
		if section != previous {
			heading(out, "\n"+section)
			previous, topic = section, ""
		}
		label := finding.Topic
		if topic == label {
			label = strings.Repeat(" ", ui.DisplayWidth(label))
		}
		topic = finding.Topic
		title := finding.Title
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
		if detail {
			printEvidence(out, finding)
		}
	}
}

func printEvidence(out *ui.Output, finding studioctlserver.UpgradeFinding) {
	if finding.Guidance != "" && finding.Guidance != finding.Title {
		out.Println("    " + finding.Guidance)
	}
	for _, item := range finding.Evidence {
		location := item.Path
		if item.Line > 0 {
			location += fmt.Sprintf(":%d", item.Line)
		}
		if item.Symbol != "" {
			location += "  " + item.Symbol
		}
		out.Println("    " + location)
	}
}

func printChanges(out *ui.Output, changes []studioctlserver.UpgradeChange) {
	if len(changes) == 0 {
		return
	}
	heading(out, "\nFiles")
	for _, change := range changes {
		state := ""
		if change.Staged {
			state = " (staged)"
		} else if change.Applied {
			state = " (applied)"
		}
		out.Printlnf("  %-7s  %s%s", change.Operation, change.Path, state)
	}
}

func diagnostic(status studioctlserver.AppUpgradeStatus) bool {
	return status != studioctlserver.AppUpgradeStatusOK && status != studioctlserver.AppUpgradeStatusSkip &&
		status != studioctlserver.AppUpgradeStatusInfo
}

func hasLegacyDiagnostics(result studioctlserver.AppUpgradeResult) bool {
	if result.Error != "" || result.Output != "" {
		return true
	}
	for _, step := range result.Steps {
		if !step.Structured &&
			slices.ContainsFunc(
				step.Messages,
				func(m studioctlserver.AppUpgradeMessage) bool { return diagnostic(m.Status) },
			) {
			return true
		}
	}
	return false
}

// Unconverted warnings and failures remain visible even in compact output.
// Keep the step as a heading so long lists don't repeat labels or paths.
func renderRemainingSteps(out *ui.Output, steps []studioctlserver.AppUpgradeStep, verbose bool) {
	for _, step := range steps {
		if step.Structured {
			continue
		}
		started := false
		for _, message := range step.Messages {
			if !verbose && !diagnostic(message.Status) {
				continue
			}
			if !started {
				heading(out, "\n"+step.Name)
				started = true
			}
			out.Printlnf("  %-4s  %s", message.Status, message.Text)
		}
	}
}
