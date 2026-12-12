package app

import (
	"fmt"
	"slices"
	"strconv"
	"strings"

	"altinn.studio/studioctl/internal/studioctlserver"
)

// findingText is the terminal's vocabulary. Keep the wire and saved report
// unchanged so another client can present the same decisions in its language.
func findingText(f studioctlserver.UpgradeFinding) (string, string) {
	if f.Title != "" {
		return f.Title, f.Guidance
	}
	if f.Topic == "Task settings" {
		return layoutText(f)
	}
	if f.Disposition == blockedStatus && f.Topic == "metadata" {
		title, _ := metadataText(f)
		return title + " (blocked)", "Resolve the prerequisite and rerun the upgrade."
	}
	switch f.Code {
	case "project.packageSearchFailed":
		return "Package search failed", "Check access to the configured NuGet sources and retry."
	case "project.noCompatibleTarget":
		return "No compatible package version found", "Check whether the required app packages are available from the configured NuGet sources."
	case "project.uneditableVersion":
		return "Update the app library version manually", "Review the shared package version. Use explicit v8 versions on the app project references before retrying, or upgrade the dependencies manually."
	default:
		return metadataText(f)
	}
}

func metadataText(f studioctlserver.UpgradeFinding) (string, string) {
	switch f.Code {
	case "metadata.pdfBinding":
		return "Review PDF creation and task bindings", "Check the enablePdfCreation, appLogic and task declarations. The original PDF flags and process were kept."
	case "metadata.convertTaskId":
		return bindingCount(f, "task binding", "task bindings"), "Replace taskId with a one-item taskIds list."
	case "metadata.emptyTaskId":
		return bindingCount(
			f,
			"empty taskId property",
			"empty taskId properties",
		), "Remove empty taskId properties. They bind no tasks."
	case "metadata.redundantTaskId":
		return bindingCount(
			f,
			"redundant taskId property",
			"redundant taskId properties",
		), "The task already appears in taskIds."
	case "metadata.conflictingBinding":
		return "Resolve conflicting task bindings", "The taskId is missing from taskIds. Keep the intended tasks in taskIds and remove taskId."
	case "metadata.duplicateBinding":
		return "Resolve repeated task bindings", "Keep one taskIds property per data type and remove the old taskId declarations."
	case "metadata.ambiguousDataType":
		return "Identify the data type", "Give each data type one unique ID before migrating its task bindings."
	case "metadata.invalidTaskId":
		return "Check invalid taskId values", "Replace each invalid taskId with the intended list of task IDs in taskIds."
	case "metadata.invalidTaskIds":
		return "Check invalid taskIds lists", "Use an array of task ID strings and remove the obsolete taskId."
	case "metadata.duplicateEFormidling":
		return "Resolve repeated eFormidling blocks", "Keep one eFormidling configuration in applicationmetadata.json and rerun the upgrade."
	case "metadata.duplicateDataTypes":
		return "Resolve repeated dataTypes properties", "Combine the declarations into a single dataTypes array."
	case "metadata.unreadable":
		return "Check application metadata", "Check the UTF-8 encoding, JSON syntax and dataTypes array."
	case "metadata.verificationFailed":
		return "Could not verify task bindings", "The proposed metadata did not preserve the intended task bindings."
	default:
		return f.Code, f.Guidance
	}
}

func bindingCount(f studioctlserver.UpgradeFinding, singular, plural string) string {
	if len(f.Evidence) == 1 {
		return "1 " + singular
	}
	return fmt.Sprintf("%d %s", len(f.Evidence), plural)
}

func bindingLabel(site *studioctlserver.TaskBindingLocation) string {
	label := fmt.Sprintf("dataTypes[%d]", site.DataTypeIndex)
	if site.DataTypeID != "" {
		label = strconv.Quote(site.DataTypeID)
	}
	if site.TaskIDs != nil {
		ids := make([]string, len(site.TaskIDs))
		for i, id := range site.TaskIDs {
			ids[i] = strconv.Quote(id)
		}
		if site.TaskID != "" {
			label += "  taskId=" + strconv.Quote(site.TaskID)
		}
		label += "  taskIds=[" + strings.Join(ids, ", ") + "]"
	} else if site.TaskID != "" {
		label += " → " + strconv.Quote(site.TaskID)
	}
	if site.DiagnosticID != "" {
		label += "  " + site.DiagnosticID
	}
	return label
}

// LegacyUpgradeResult preserves the shape and manual actions of apply --json.
// Typed rules no longer manufacture step messages. Render them only here, where
// older consumers have no report from which to recover the decision.
func LegacyUpgradeResult(result studioctlserver.AppUpgradeResult) studioctlserver.AppUpgradeResult {
	if result.Report == nil {
		return result
	}
	messages := make(map[string][]studioctlserver.AppUpgradeMessage)
	for _, finding := range result.Report.Findings {
		if finding.Disposition == "" || finding.RuleID == "" {
			continue
		}
		title, guidance := findingText(finding)
		parts := []string{title}
		if finding.Subject != "" {
			parts[0] += " (" + finding.Subject + ")"
		}
		if guidance != "" {
			parts = append(parts, guidance)
		}
		for _, evidence := range finding.Evidence {
			parts = append(parts, evidenceLabel(evidence))
		}
		messages[finding.RuleID] = append(messages[finding.RuleID], studioctlserver.AppUpgradeMessage{
			Text: strings.Join(parts, "\n"), Status: legacyStatus(finding),
		})
	}
	result.Report = nil
	result.Steps = slices.Clone(result.Steps)
	for i := range result.Steps {
		step := &result.Steps[i]
		if extra := messages[step.RuleID]; len(extra) > 0 {
			step.Messages = slices.Concat(step.Messages, extra)
		}
		step.RuleID = ""
		step.Structured = false
	}
	return result
}

func legacyStatus(finding studioctlserver.UpgradeFinding) studioctlserver.AppUpgradeStatus {
	if finding.Severity == manualStatus {
		return studioctlserver.AppUpgradeStatusTodo
	}
	switch finding.Disposition {
	case "verified":
		return studioctlserver.AppUpgradeStatusOK
	case failedStatus:
		return studioctlserver.AppUpgradeStatusFail
	case manualStatus:
		return studioctlserver.AppUpgradeStatusTodo
	default:
		return studioctlserver.AppUpgradeStatusSkip
	}
}
