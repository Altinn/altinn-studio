using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Finds a task's UI settings for the steps that run after the layout-set migration: in the task folder
/// (<c>ui/&lt;taskId&gt;/Settings.json</c>) that migration made, or, when it was held back, in the layout set
/// <c>layout-sets.json</c> still maps the task to.
/// </summary>
internal sealed class TaskUiSettings
{
    private readonly string _projectFolder;
    private readonly Lazy<(V8LayoutSets? Document, string? Error)?> _layoutSets;
    private readonly Lazy<ValueList<string>> _verifiedTaskFolders;

    internal TaskUiSettings(UpgradeApp files)
    {
        _projectFolder = files.Root;
        var ui = UpgradeApp.UiDirectory(files.Root);
        UiFolder = Directory.Exists(ui) ? ui : null;
        _layoutSets = new(() => ReadLayoutSets(ui));
        // A retained mapping can describe a partial conversion. Reuse the same collision,
        // binding and copy checks against this revision, only if a later rule needs proof.
        _verifiedTaskFolders = new(() => new LayoutSetsToTaskUiMigrator(files).ReadLayoutPlan().VerifiedTaskFolders);
    }

    // One task or PDF pass may resolve many folders against the same retained v8 mapping.
    internal (V8LayoutSets? Document, string? Error)? LayoutSets => _layoutSets.Value;

    internal bool CanUseTaskFolder(string taskId) =>
        LayoutSets is null || _verifiedTaskFolders.Value.Contains(taskId, StringComparer.Ordinal);

    private static (V8LayoutSets? Document, string? Error)? ReadLayoutSets(string ui)
    {
        var file = Path.Combine(ui, AppPaths.LayoutSetsFileName);
        if (!File.Exists(file))
            return null;

        if (!TextContent.TryDecode(File.ReadAllBytes(file), out var decoded))
            return (null, "invalid UTF-8 encoding");

        var document = V8LayoutSets.Parse(decoded.Value, out var error);
        return (document, document is null && error != default ? error.ToString() : null);
    }

    /// <summary>The app's ui folder; null when it has none.</summary>
    public string? UiFolder { get; }

    /// <summary>A path as the upgrade reports it: relative to the project folder, with forward slashes.</summary>
    public string DisplayPath(string path) => UpgradeEvidence.Relative(_projectFolder, path);

    /// <summary>
    /// The data model the task's UI settings name: <c>defaultDataType</c> in the task folder, where the layout-set
    /// migration moves the layout set's <c>dataType</c>, or else the <c>dataType</c> of the task's layout set; null
    /// when neither names one. A file that is not valid JSON is reported through <paramref name="findings"/> and
    /// skipped.
    /// </summary>
    public string? FindDataTypeForTask(string taskId, List<UpgradeFinding>? findings = null) =>
        FindDataType(taskId, isTask: true, findings);

    /// <summary>
    /// The data model of the layout set <paramref name="layoutSetId"/>, as <see cref="FindDataTypeForTask"/> finds
    /// a task's: <c>defaultDataType</c> in the folder the layout-set migration named after the layout set, or else
    /// its <c>dataType</c> in layout-sets.json.
    /// </summary>
    public string? FindDataTypeForLayoutSet(string layoutSetId, List<UpgradeFinding>? findings = null) =>
        FindDataType(layoutSetId, isTask: false, findings);

    private string? FindDataType(string folderName, bool isTask, List<UpgradeFinding>? findings)
    {
        if (UiFolder is not { } uiFolder)
            return null;

        var owner = isTask ? $"task '{folderName}'" : $"layout set '{folderName}'";
        var settingsFile = Path.Combine(uiFolder, folderName, AppPaths.TaskSettingsFileName);
        if (UpgradeApp.IsPlainFolderName(folderName) && File.Exists(settingsFile))
        {
            var settings = V9TaskSettingsDocument.Parse(File.ReadAllBytes(settingsFile));
            if (settings is null)
            {
                var path = DisplayPath(settingsFile);
                findings?.Add(
                    UpgradeFinding.Warning(
                        "process.unreadableModelSettings",
                        $"{path} is not valid JSON for task settings or has ambiguous declarations, "
                            + $"so the data model of {owner} was not read from it.",
                        [new(path, 0, "defaultDataType")]
                    )
                );
            }
            else if (settings.DefaultDataType is { } dataType)
            {
                return dataType;
            }
        }

        if (LayoutSets is not { } mapping)
            return null;
        if (mapping.Document is not { } document)
        {
            var path = DisplayPath(Path.Combine(uiFolder, AppPaths.LayoutSetsFileName));
            var diagnostic = mapping.Error ?? "invalid layout-sets.json";
            findings?.Add(
                UpgradeFinding.Warning(
                    "process.unreadableModelMapping",
                    $"{path} is not valid JSON ({diagnostic}), so the data model of {owner} was not read from it.",
                    [new(path, 0, "sets")]
                )
            );
            return null;
        }

        var layout = isTask ? document.FirstForTask(folderName) : document.FirstWithId(folderName);
        return string.IsNullOrWhiteSpace(layout?.DataType) ? null : layout.DataType;
    }
}
