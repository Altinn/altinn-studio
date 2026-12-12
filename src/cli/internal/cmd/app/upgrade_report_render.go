package app

import (
	"fmt"
	"slices"
	"strings"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// Frontend v4 and backend v8 return text. V9 also uses this path for any
// diagnostic that cannot be stored in the structured report.
func printUpgradeOutput(out *ui.Output, result studioctlserver.AppUpgradeResult) {
	if result.Output != "" {
		out.Print(result.Output)
	}
	if result.Error != "" {
		out.Diagnostic(result.Error, ui.CellStyleError)
	}
}

// renderRemainingSteps emits one heading per step, never the text of an
// already represented finding. Show the complete diagnostic, including any
// supporting information, when a step requires attention.
func renderRemainingSteps(out *ui.Output, steps []studioctlserver.AppUpgradeStep, verbose bool) {
	for _, step := range steps {
		// Only a failed tool's transient output may add information to a structured step.
		if step.Structured && (!verbose || !hasToolFailure(step)) || !verbose && !hasDiagnostic(step) {
			continue
		}
		out.Println("\n" + out.Styled(step.Name, ui.CellStyleBold))
		for _, message := range step.Messages {
			if !verbose &&
				(message.Status == studioctlserver.AppUpgradeStatusSkip || message.Status == studioctlserver.AppUpgradeStatusOK) {
				continue
			}
			status := out.Styled(fmt.Sprintf("%-4s", message.Status), upgradeStatusStyle(message.Status))
			// Align continuations with the message, independent of ANSI styling.
			text := strings.ReplaceAll(strings.ReplaceAll(message.Text, "\r\n", "\n"), "\r", "\n")
			lines := strings.Split(strings.TrimSuffix(text, "\n"), "\n")
			out.Printlnf("  %s  %s", status, lines[0])
			for _, line := range lines[1:] {
				out.Println("        " + line)
			}
		}
	}
}

func upgradeStatusStyle(status studioctlserver.AppUpgradeStatus) ui.CellStyle {
	switch status {
	case studioctlserver.AppUpgradeStatusOK:
		return ui.CellStyleSuccess
	case studioctlserver.AppUpgradeStatusSkip:
		return ui.CellStyleDim
	case studioctlserver.AppUpgradeStatusWarn:
		return ui.CellStyleWarning
	case studioctlserver.AppUpgradeStatusTodo:
		return ui.CellStyleAction
	case studioctlserver.AppUpgradeStatusFail:
		return ui.CellStyleError
	case studioctlserver.AppUpgradeStatusInfo:
		return ui.CellStyleInfo
	default:
		return ui.CellStyleDefault
	}
}

// printUpgradeVerdict closes an older text-based upgrade.
func printUpgradeVerdict(out *ui.Output, exitCode int) {
	switch exitCode {
	case studioctlserver.AppUpgradeExitSuccess:
		out.Println(out.Styled("Please verify that the application is still working as expected.", ui.CellStyleSuccess))
	case studioctlserver.AppUpgradeExitManualRequired:
		out.Diagnostic(
			"Upgrade completed, but some steps need manual follow-up. Please review the warnings above.",
			ui.CellStyleWarning,
		)
	default:
		out.Diagnostic("Upgrade completed with errors. Please check for errors in the log above.", ui.CellStyleWarning)
	}
}

func hasDiagnostic(step studioctlserver.AppUpgradeStep) bool {
	return slices.ContainsFunc(step.Messages, func(m studioctlserver.AppUpgradeMessage) bool {
		return m.Status != studioctlserver.AppUpgradeStatusOK && m.Status != studioctlserver.AppUpgradeStatusSkip &&
			m.Status != studioctlserver.AppUpgradeStatusInfo
	})
}

func hasLegacyDiagnostics(result studioctlserver.AppUpgradeResult) bool {
	return result.Error != "" || result.Output != "" ||
		slices.ContainsFunc(result.Steps, func(step studioctlserver.AppUpgradeStep) bool {
			return !step.Structured && hasDiagnostic(step)
		})
}

func hasToolFailure(step studioctlserver.AppUpgradeStep) bool {
	return slices.ContainsFunc(step.Messages, func(message studioctlserver.AppUpgradeMessage) bool {
		return message.Status == studioctlserver.AppUpgradeStatusFail
	})
}
