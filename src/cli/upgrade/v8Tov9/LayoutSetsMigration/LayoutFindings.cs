using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppUpgrade.v8Tov9.LayoutSetsMigration;

/// <summary>The upgrade's decisions about what to retain and how to fix a blocked conversion.</summary>
internal static class LayoutFindings
{
    internal static UpgradeFinding Binding(string id, string source, TaskBindingIssue issue) =>
        issue switch
        {
            TaskBindingIssue.MissingDataType => Blocked(
                id,
                "missing",
                $"Layout set '{source}' had no dataType in layout-sets.json. Connect a data model to '{id}' and rerun the upgrade."
            ),
            TaskBindingIssue.MetadataUnavailable => Blocked(
                id,
                "unavailable",
                $"Cannot check the data type mapped to '{id}'. Restore a valid applicationmetadata.json and rerun the upgrade.",
                new UpgradeEvidence(TaskBindingReader.Metadata, 0, "dataTypes")
            ),
            TaskBindingIssue.UndeclaredDataType => Blocked(
                id,
                "notFound",
                $"The data type mapped to '{id}' is not declared in applicationmetadata.json. Correct the mapping and rerun the upgrade.",
                new UpgradeEvidence(TaskBindingReader.Metadata, 0, "dataTypes")
            ),
            TaskBindingIssue.ProcessUnavailable => Blocked(
                id,
                "process",
                $"The process definition is invalid or ambiguous. Check the declaration of '{id}' before rerunning the upgrade.",
                new UpgradeEvidence(TaskBindingReader.Process, 0, id)
            ),
            TaskBindingIssue.UnknownTaskType => UpgradeFinding.Decision(
                "task.defaultDataType.unknownTaskType",
                "Task settings",
                "checkTaskType",
                UpgradeSeverity.Manual,
                UpgradeDisposition.Manual,
                [
                    new UpgradeEvidence(TaskBindingReader.Process, 0, id),
                    UpgradeEvidence.InApp("ui/layout-sets.json", 0, id),
                ]
            ) with
            {
                Subject = id,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };

    internal static UpgradeFinding SettingsConflict(string id, string folder) =>
        Blocked(
            id,
            "conflict",
            $"Settings.json for '{folder}' is invalid or conflicts with the layout mapping for '{id}'. Reconcile the files and rerun the upgrade.",
            UpgradeEvidence.InApp($"ui/{folder}/Settings.json", 0, "defaultDataType")
        );

    internal static UpgradeFinding DuplicateId(DuplicateDataType duplicate) =>
        new(
            "task.defaultDataType.duplicateId",
            "Task settings",
            "resolveDuplicateDataType",
            duplicate.Id,
            UpgradeSeverity.Manual,
            $"Resolve duplicate data type ID '{duplicate.Id}'",
            $"applicationmetadata.json declares the data type ID '{duplicate.Id}' more than once. "
                + "Give each data type a unique ID, update references to any renamed IDs and rerun the upgrade.",
            [
                .. duplicate.Indices.Select(index => new UpgradeEvidence(
                    TaskBindingReader.Metadata,
                    0,
                    $"dataTypes[{index}].id"
                )),
            ]
        );

    internal static UpgradeFinding Ambiguous(string id, string message) => Blocked(id, "ambiguous", message);

    private static UpgradeFinding Blocked(
        string id,
        string reason,
        string guidance,
        params UpgradeEvidence[] evidence
    ) =>
        new(
            $"task.defaultDataType.{reason}",
            "Task settings",
            reason == "ambiguous" ? "resolveLayoutMapping" : "connectDataModel",
            id,
            UpgradeSeverity.Manual,
            reason == "ambiguous" ? $"Resolve the layout mapping for {id}" : $"Connect a data model to {id}",
            guidance,
            [UpgradeEvidence.InApp("ui/layout-sets.json", 0, id), .. evidence]
        );

    internal static UpgradeFinding InvalidMapping() =>
        new(
            "layout.mapping.invalid",
            "Task settings",
            "resolveLayoutMapping",
            "layout-sets.json",
            UpgradeSeverity.Manual,
            "Repair the layout mapping",
            "Check layout-sets.json. Each layout set and task ID must name a single UI folder.",
            [UpgradeEvidence.InApp("ui/layout-sets.json", 0, "sets")]
        );

    internal static UpgradeFinding GlobalSettings() =>
        new(
            "layout.settings.conflict",
            "Task settings",
            "reconcileGlobalSettings",
            "Settings.json",
            UpgradeSeverity.Manual,
            "Reconcile global UI settings",
            "The existing UI settings differ from uiSettings in layout-sets.json. Reconcile the files and rerun the upgrade.",
            [
                UpgradeEvidence.InApp("ui/layout-sets.json", 0, "uiSettings"),
                UpgradeEvidence.InApp("ui/Settings.json", 0, ""),
            ]
        );

    internal static UpgradeFinding Subform(string taskId, LayoutSet set) =>
        new(
            "layout.subform.task",
            "Task settings",
            "reviewSubform",
            taskId,
            UpgradeSeverity.Manual,
            $"Check the UI for {taskId}",
            $"Layout set '{set.Id}' is a subform, so it kept its folder instead of moving to task folder "
                + $"'{taskId}', which it also lists. Task '{taskId}' has no UI folder now. If it should show the "
                + $"subform's pages, copy folder '{set.Id}' to '{taskId}'"
                + (set.Type is null ? "." : " and remove \"type\" from the copy's Settings.json."),
            [UpgradeEvidence.InApp($"ui/{set.Id}", 0, taskId)]
        );
}
