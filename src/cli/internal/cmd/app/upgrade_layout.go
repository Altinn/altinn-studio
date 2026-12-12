package app

import (
	"fmt"
	"strconv"

	"altinn.studio/studioctl/internal/studioctlserver"
)

// layoutText translates the original declarations, even when a successful
// migration has already retired layout-sets.json.
func layoutText(f studioctlserver.UpgradeFinding) (string, string) {
	switch f.Code {
	case "task.defaultDataType.missing":
		return "Connect a data model", fmt.Sprintf(
			"Set dataType for %s in layout-sets.json and rerun the upgrade.", layoutSetName(f))
	case "task.defaultDataType.unavailable":
		return "Restore application metadata", "Check applicationmetadata.json and its dataTypes array before rerunning the upgrade."
	case "task.defaultDataType.notFound":
		model := "the mapped data type"
		if set := sourceLayout(f); set != nil && set.DataType != "" {
			model = strconv.Quote(set.DataType)
		}
		return "Check the mapped data type", fmt.Sprintf(
			"Declare %s in applicationmetadata.json or correct the mapping in layout-sets.json.", model)
	case "task.defaultDataType.process":
		return "Check the process definition", "Repair the invalid or ambiguous task declaration in process.bpmn and rerun the upgrade."
	case "task.defaultDataType.unknownTaskType":
		return "Check the task type", "Check its exact spelling in process.bpmn. For a custom task, verify whether it needs a default data type."
	case "task.defaultDataType.conflict":
		return "Reconcile task settings", "Check Settings.json for invalid JSON or differences from the source layout and its mapping."
	case "task.defaultDataType.duplicateId":
		return "Resolve duplicate data type IDs", "Give each data type in applicationmetadata.json a unique ID and update references to any renamed IDs."
	case "task.defaultDataType.ambiguous":
		return layoutConflictText(f)
	case "layout.mapping.invalid":
		return "Repair the layout mapping", "Check layout-sets.json. Each layout set and task ID must name a single UI folder."
	case "layout.settings.conflict":
		return "Reconcile global UI settings", "Check the spelling and contents of ui/Settings.json against uiSettings in layout-sets.json."
	case "layout.subform.task":
		return subformText(f)
	default:
		return f.Code, f.Guidance
	}
}

func layoutConflictText(f studioctlserver.UpgradeFinding) (string, string) {
	switch f.ActionID {
	case "resolveSettingsPath":
		return "Check the settings path", "Make sure Settings.json is a file and its name matches this spelling and case."
	case "checkLayoutFolderName":
		return "Check the layout folder", "Match the folder name and case to the layout set ID. Move any file occupying that path."
	case "deduplicateLayoutSet":
		return "Resolve duplicate layout sets", "Give each layout set a unique ID, including on case-insensitive filesystems."
	case "resolveLayoutMapping":
		return "Resolve conflicting layout mappings", "Multiple mappings target the same folder. Consolidate them or give them distinct task folders."
	case "avoidSourceOverwrite":
		return "Protect the source layout", "The task folder is also the source of another layout set. Rename one of the folders and update its mapping."
	case "resolveDestination":
		return "Check the task folder", "Move the file or differently spelled folder that already occupies the destination."
	case "restoreLayoutFolder":
		return "Restore the missing UI", fmt.Sprintf(
			"Restore %s or the task folder %q before rerunning the upgrade.",
			layoutSetName(f),
			f.Subject,
		)
	case "reconcileFolders":
		return "Reconcile existing UI files", fmt.Sprintf(
			"Compare %s with the existing task folder %q and keep the intended content.",
			layoutSetName(f),
			f.Subject,
		)
	default:
		return f.Code, f.Guidance
	}
}

func subformText(f studioctlserver.UpgradeFinding) (string, string) {
	set := sourceLayout(f)
	source := "the subform folder"
	if set != nil && set.LayoutSetID != "" {
		source = strconv.Quote("App/ui/" + set.LayoutSetID)
	}
	guidance := "Only a subform supplies this task’s UI. The original layout mapping was kept. "
	guidance += fmt.Sprintf("To show the same pages, copy %s to %q.", source, "App/ui/"+f.Subject)
	if set != nil && set.Type != "" {
		guidance += " Remove \"type\" from the copy's Settings.json."
	}
	return "Check the task UI", guidance + " Check the data model for this task, then rerun the upgrade."
}

func layoutSetName(f studioctlserver.UpgradeFinding) string {
	if set := sourceLayout(f); set != nil && set.LayoutSetID != "" {
		return "layout set " + strconv.Quote(set.LayoutSetID)
	}
	return "the source layout set"
}

func sourceLayout(f studioctlserver.UpgradeFinding) *studioctlserver.LayoutSetLocation {
	for _, e := range f.Evidence {
		if e.Layout != nil {
			return e.Layout
		}
	}
	return nil
}

// Keep the declaration visible for each side of a collision.
func layoutLabel(layout *studioctlserver.LayoutSetLocation) string {
	label := strconv.Quote(layout.LayoutSetID)
	if layout.DataType != "" {
		label += "  dataType=" + strconv.Quote(layout.DataType)
	}
	if layout.Type != "" {
		label += "  type=" + strconv.Quote(layout.Type)
	}
	return label
}
