package app

import (
	"fmt"
	"slices"
	"strings"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// upgradeStatusWidth fixes the width of the status column, so it stays four cells wide - the widest
// label - even in a run that only reported OK.
const upgradeStatusWidth = 4

// PrintUpgradeResult shows the outcome first. Older servers only send the execution log.
func PrintUpgradeResult(out *ui.Output, result studioctlserver.AppUpgradeResult, verbose bool) {
	if result.Report != nil {
		renderUpgradeReport(out, result.Report, verbose)
		if verbose && len(result.Steps) > 0 {
			upgradeHeading(out, "Migration details")
			renderUpgradeSteps(out, result.Steps)
		}
		return
	}
	renderUpgradeSteps(out, result.Steps)
	if result.Error != "" {
		out.Error(result.Error)
	}
	printUpgradeVerdict(out, result)
}

// renderUpgradeSteps prints the steps studioctl-server reported: each message with its status
// label and the migration step it belongs to. For example:
//
//	OK    Project file  Altinn.App packages set to 9.0.1
//	WARN  Project file  Verify that the project restores
func renderUpgradeSteps(out *ui.Output, steps []studioctlserver.AppUpgradeStep) {
	table := ui.NewTable(
		ui.NewColumn("").WithWidth(upgradeStatusWidth),
		ui.NewColumn(""),
		ui.NewColumn(""),
	).Indent(1)

	skipped := 0
	for _, step := range steps {
		if len(step.Messages) > 0 &&
			!slices.ContainsFunc(step.Messages, func(message studioctlserver.AppUpgradeMessage) bool {
				return message.Status != studioctlserver.AppUpgradeStatusSkip
			}) {
			skipped++
			continue
		}
		for _, message := range step.Messages {
			label, labelStyle, textStyle := upgradeStatusStyle(message.Status)
			for i, line := range splitByNewLines(message.Text) {
				labelCell := ui.Empty()
				stepNameCell := ui.Empty()
				if i == 0 {
					labelCell = ui.Cell{Text: label, Style: labelStyle}
					stepNameCell = ui.Cell{Text: step.Name, Style: ui.CellStyleBold}
				}
				table.Row(labelCell, stepNameCell, ui.Cell{Text: line, Style: textStyle})
			}
			renderUpgradeLocations(table, message)
		}
	}

	out.RenderTable(table)
	if skipped > 0 {
		noun := "steps"
		if skipped == 1 {
			noun = "step"
		}
		summary := ui.NewTable(ui.NewColumn(""))
		summary.Row(ui.Dim(fmt.Sprintf("%d %s had nothing to change", skipped, noun)))
		out.RenderTable(summary)
	}
}

// Show where to act without listing every successful edit and staged file again.
func renderUpgradeLocations(table *ui.Table, message studioctlserver.AppUpgradeMessage) {
	if message.Status != studioctlserver.AppUpgradeStatusTodo &&
		message.Status != studioctlserver.AppUpgradeStatusWarn &&
		message.Status != studioctlserver.AppUpgradeStatusFail {
		return
	}
	for _, at := range message.Evidence {
		if location := upgradeLocation(message.Text, at); location != "" {
			table.Row(ui.Empty(), ui.Empty(), ui.Text("  "+location))
		}
	}
}

func upgradeLocation(message string, at studioctlserver.AppUpgradeLocation) string {
	if at.Line == 0 && at.Symbol == "" && strings.Contains(message, at.Path) {
		return ""
	}
	location := at.Path
	if at.Line > 0 {
		location += fmt.Sprintf(":%d", at.Line)
	}
	if at.Symbol != "" {
		location += "  " + at.Symbol
	}
	return location
}

func splitByNewLines(text string) []string {
	normalized := strings.ReplaceAll(strings.ReplaceAll(text, "\r\n", "\n"), "\r", "\n")
	return strings.Split(strings.TrimSuffix(normalized, "\n"), "\n")
}

// upgradeStatusStyle gives a status the label to print and the styles for that label and for the message
// text.
func upgradeStatusStyle(status studioctlserver.AppUpgradeStatus) (string, ui.CellStyle, ui.CellStyle) {
	switch status {
	case studioctlserver.AppUpgradeStatusOK:
		return string(status), ui.CellStyleSuccess, ui.CellStyleDefault
	case studioctlserver.AppUpgradeStatusSkip:
		// Dim the text as well: a migration that was not needed is a non-event, and there are many.
		return string(status), ui.CellStyleDim, ui.CellStyleDim
	case studioctlserver.AppUpgradeStatusWarn:
		return string(status), ui.CellStyleWarning, ui.CellStyleDefault
	case studioctlserver.AppUpgradeStatusTodo:
		return string(status), ui.CellStyleAction, ui.CellStyleDefault
	case studioctlserver.AppUpgradeStatusFail:
		return string(status), ui.CellStyleError, ui.CellStyleDefault
	case studioctlserver.AppUpgradeStatusInfo:
		return string(status), ui.CellStyleInfo, ui.CellStyleDefault
	default:
		return string(studioctlserver.AppUpgradeStatusInfo), ui.CellStyleInfo, ui.CellStyleDefault
	}
}

// printUpgradeVerdict closes every upgrade with what its exit code means.
func printUpgradeVerdict(out *ui.Output, result studioctlserver.AppUpgradeResult) {
	switch result.ExitCode {
	case studioctlserver.AppUpgradeExitSuccess:
		out.Success("Please verify that the application is still working as expected.")
	case studioctlserver.AppUpgradeExitManualRequired:
		message := result.Message
		if message == "" || message == "upgrade completed" {
			message = "Upgrade completed, but some steps need manual follow-up. Please review the warnings above."
		}
		out.Warning(message)
	default:
		out.Warning("Upgrade completed with errors. Please check for errors in the log above.")
	}
}
