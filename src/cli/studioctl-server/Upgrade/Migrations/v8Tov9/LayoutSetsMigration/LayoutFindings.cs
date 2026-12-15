using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;

/// <summary>Decisions about a layout conversion. Each affected mapping is evidence for one action.</summary>
internal static class LayoutFindings
{
    private static readonly AppPath _metadata = AppPath.Parse(AppPaths.Metadata);
    private static readonly AppPath _process = AppPath.Parse(AppPaths.Process);
    private static readonly AppPath _layoutSets = AppPath.Parse(AppPaths.LayoutSets);
    private static readonly AppPath _uiSettings = AppPath.Parse(AppPaths.UiSettings);

    internal static UpgradeFinding Binding(
        V9UiBindings bindings,
        string id,
        LayoutSet source,
        V9UiBindingIssue issue,
        string? dataType = null
    ) =>
        issue switch
        {
            V9UiBindingIssue.MissingDataType => UpgradeFinding.Manual(
                "layouts.missingDataType",
                $"Layout set '{source.Id}' had no dataType in layout-sets.json. Connect the data model for task '{id}' and rerun the upgrade.",
                [Mapping(source)]
            ),
            V9UiBindingIssue.MetadataUnavailable => UpgradeFinding.Manual(
                "layouts.metadataUnavailable",
                $"Check applicationmetadata.json and its dataTypes array before migrating task '{id}'.",
                [Mapping(source), new UpgradeEvidence(bindings.Metadata ?? _metadata, 0, "dataTypes")]
            ),
            V9UiBindingIssue.UndeclaredDataType => UpgradeFinding.Manual(
                "layouts.undeclaredDataType",
                $"Declare '{dataType ?? source.Source.DataType}' in applicationmetadata.json or correct the mapping of layout set '{source.Id}' to task '{id}'.",
                [Mapping(source), new UpgradeEvidence(bindings.Metadata ?? _metadata, 0, "dataTypes")]
            ),
            V9UiBindingIssue.ProcessUnavailable => UpgradeFinding.Manual(
                "layouts.processUnavailable",
                $"Repair the declaration of task '{id}' in process.bpmn.",
                [Mapping(source), new UpgradeEvidence(bindings.Process ?? _process, 0, id)]
            ),
            V9UiBindingIssue.UnknownTaskType => UpgradeFinding.Manual(
                "layouts.unknownTaskType",
                $"Check the type of task '{id}' in process.bpmn. For a custom task, verify whether it needs a default data type.",
                [new UpgradeEvidence(bindings.Process ?? _process, 0, id), Mapping(source)]
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };

    internal static UpgradeFinding SettingsConflict(string id, LayoutSet source, string folder) =>
        UpgradeFinding.Manual(
            "layouts.settingsConflict",
            $"Check Settings.json for task '{id}' against layout set '{source.Id}' and its mapping.",
            [Mapping(source), UpgradeEvidence.File(AppPaths.TaskSettings(folder), symbol: "defaultDataType")]
        );

    internal static UpgradeFinding SettingsCollision(string folder) =>
        UpgradeFinding.Manual(
            "layouts.settingsPathCollision",
            $"Make sure Settings.json in '{folder}' is a file and matches this spelling and case.",
            [UpgradeEvidence.File(AppPaths.TaskSettings(folder))]
        );

    internal static UpgradeFinding FolderNameCollision(LayoutSet set) =>
        UpgradeFinding.Manual(
            "layouts.folderNameCollision",
            $"Check the name and case of layout folder '{set.Id}' and move any file occupying that path.",
            [Mapping(set)]
        );

    internal static UpgradeFinding DuplicateSource(LayoutSet first, LayoutSet second) =>
        UpgradeFinding.Manual(
            "layouts.duplicateLayoutSet",
            $"Give each layout set named '{second.Id}' a unique ID, including on case-insensitive filesystems.",
            [Mapping(first), Mapping(second)]
        );

    internal static UpgradeFinding DuplicateDestination(string id, LayoutSet first, LayoutSet second) =>
        UpgradeFinding.Manual(
            "layouts.duplicateDestination",
            $"Layout sets '{first.Id}', '{second.Id}' map to '{id}'. Consolidate them or give them distinct task folders.",
            [Mapping(first), Mapping(second)]
        );

    internal static UpgradeFinding SourceOverwrite(string id, LayoutSet source, LayoutSet other) =>
        UpgradeFinding.Manual(
            "layouts.sourceOverwrite",
            $"Folder '{id}' is also a source for another layout set. Check the mappings of '{source.Id}', '{other.Id}'.",
            [Mapping(source), Mapping(other)]
        );

    internal static UpgradeFinding DestinationCollision(string id, LayoutSet source) =>
        UpgradeFinding.Manual(
            "layouts.destinationCollision",
            $"Move the file or differently spelled folder occupying '{id}' before migrating '{source.Id}'.",
            [Mapping(source)]
        );

    internal static UpgradeFinding MissingFolder(string id, LayoutSet source) =>
        UpgradeFinding.Manual(
            "layouts.missingFolder",
            $"Restore layout set '{source.Id}' or task folder '{id}' before rerunning the upgrade.",
            [Mapping(source)]
        );

    internal static UpgradeFinding ConflictingContents(string id, LayoutSet source) =>
        UpgradeFinding.Manual(
            "layouts.conflictingFolders",
            $"Compare layout set '{source.Id}' with the existing task folder '{id}' and keep the intended content.",
            [Mapping(source)]
        );

    internal static UpgradeFinding InvalidMapping() =>
        UpgradeFinding.Manual(
            "layouts.invalidMapping",
            "Check layout-sets.json. Each layout set and task ID must name a single UI folder.",
            [new UpgradeEvidence(_layoutSets, 0, "sets")]
        );

    internal static UpgradeFinding GlobalSettings() =>
        UpgradeFinding.Manual(
            "layouts.globalSettingsConflict",
            "Check the spelling and contents of ui/Settings.json against uiSettings in layout-sets.json.",
            [new UpgradeEvidence(_layoutSets, 0, "uiSettings"), new UpgradeEvidence(_uiSettings)]
        );

    internal static UpgradeFinding Subform(string taskId, LayoutSet set) =>
        UpgradeFinding.Manual(
            "layouts.subformTask",
            $"Layout set '{set.Id}' is a subform. To show the same pages for task '{taskId}', copy folder '{set.Id}' to '{taskId}'"
                + (set.Source.Type is null ? "." : " and remove \"type\" from the copy's Settings.json."),
            [Mapping(set)]
        );

    private static UpgradeEvidence Mapping(LayoutSet set) => new(_layoutSets, 0, set.Id);
}
