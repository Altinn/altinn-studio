using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.LayoutSetsMigration;

/// <summary>Decisions about a layout conversion. Each affected mapping is evidence for one action.</summary>
internal static class LayoutFindings
{
    private const string Ambiguous = "task.defaultDataType.ambiguous";

    internal static UpgradeFinding Binding(
        TaskBindings bindings,
        string id,
        LayoutSet source,
        TaskBindingIssue issue
    ) =>
        issue switch
        {
            TaskBindingIssue.MissingDataType => Manual(
                "task.defaultDataType.missing",
                "connectDataModel",
                id,
                Mapping(source)
            ),
            TaskBindingIssue.MetadataUnavailable => Manual(
                "task.defaultDataType.unavailable",
                "connectDataModel",
                id,
                Mapping(source),
                new UpgradeEvidence(bindings.Metadata?.Value ?? AppPaths.Metadata, 0, "dataTypes")
            ),
            TaskBindingIssue.UndeclaredDataType => Manual(
                "task.defaultDataType.notFound",
                "connectDataModel",
                id,
                Mapping(source),
                new UpgradeEvidence(bindings.Metadata?.Value ?? AppPaths.Metadata, 0, "dataTypes")
            ),
            TaskBindingIssue.ProcessUnavailable => Manual(
                "task.defaultDataType.process",
                "connectDataModel",
                id,
                Mapping(source),
                new UpgradeEvidence(bindings.Process?.Value ?? AppPaths.Process, 0, id)
            ),
            TaskBindingIssue.UnknownTaskType => Manual(
                "task.defaultDataType.unknownTaskType",
                "checkTaskType",
                id,
                new UpgradeEvidence(bindings.Process?.Value ?? AppPaths.Process, 0, id),
                Mapping(source)
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };

    internal static UpgradeFinding SettingsConflict(string id, LayoutSet source, string folder) =>
        Manual(
            "task.defaultDataType.conflict",
            "connectDataModel",
            id,
            Mapping(source),
            new UpgradeEvidence(AppPaths.TaskSettings(folder), 0, "defaultDataType")
        );

    internal static UpgradeFinding DuplicateId(AppFilePath metadata, DuplicateDataType duplicate) =>
        Manual(
            "task.defaultDataType.duplicateId",
            "resolveDuplicateDataType",
            duplicate.Id,
            [.. duplicate.Indices.Select(index => new UpgradeEvidence(metadata.Value, 0, $"dataTypes[{index}].id"))]
        );

    internal static UpgradeFinding SettingsCollision(string folder) =>
        Manual(Ambiguous, "resolveSettingsPath", folder, new UpgradeEvidence(AppPaths.TaskSettings(folder), 0, ""));

    internal static UpgradeFinding FolderNameCollision(LayoutSet set) =>
        Manual(Ambiguous, "checkLayoutFolderName", set.Id, Mapping(set));

    internal static UpgradeFinding DuplicateSource(LayoutSet first, LayoutSet second) =>
        Manual(Ambiguous, "deduplicateLayoutSet", second.Id, Mapping(first), Mapping(second));

    internal static UpgradeFinding DuplicateDestination(string id, LayoutSet first, LayoutSet second) =>
        Manual(Ambiguous, "resolveLayoutMapping", id, Mapping(first), Mapping(second));

    internal static UpgradeFinding SourceOverwrite(string id, LayoutSet source, LayoutSet other) =>
        Manual(Ambiguous, "avoidSourceOverwrite", id, Mapping(source), Mapping(other));

    internal static UpgradeFinding DestinationCollision(string id, LayoutSet source) =>
        Manual(Ambiguous, "resolveDestination", id, Mapping(source));

    internal static UpgradeFinding MissingFolder(string id, LayoutSet source) =>
        Manual(Ambiguous, "restoreLayoutFolder", id, Mapping(source));

    internal static UpgradeFinding ConflictingContents(string id, LayoutSet source) =>
        Manual(Ambiguous, "reconcileFolders", id, Mapping(source));

    internal static UpgradeFinding InvalidMapping() =>
        Manual(
            "layout.mapping.invalid",
            "resolveLayoutMapping",
            AppPaths.LayoutSetsFileName,
            new UpgradeEvidence(AppPaths.LayoutSets, 0, "sets")
        );

    internal static UpgradeFinding GlobalSettings() =>
        Manual(
            "layout.settings.conflict",
            "reconcileGlobalSettings",
            AppPaths.TaskSettingsFileName,
            new UpgradeEvidence(AppPaths.LayoutSets, 0, "uiSettings"),
            new UpgradeEvidence(AppPaths.UiSettings, 0, "")
        );

    internal static UpgradeFinding Subform(string taskId, LayoutSet set) =>
        Manual("layout.subform.task", "reviewSubform", taskId, Mapping(set));

    private static UpgradeEvidence Mapping(LayoutSet set) =>
        new UpgradeEvidence(AppPaths.LayoutSets, 0, set.Id) with
        {
            Layout = new LayoutSetLocation(set.Id, set.DataType, set.Type),
        };

    private static UpgradeFinding Manual(
        string code,
        string action,
        string subject,
        params UpgradeEvidence[] evidence
    ) =>
        UpgradeFinding.Decision(
            code,
            "Task settings",
            action,
            UpgradeSeverity.Manual,
            UpgradeDisposition.Manual,
            evidence
        ) with
        {
            Subject = subject,
        };
}
