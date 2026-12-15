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
    private readonly UpgradeApp _files;
    private readonly Lazy<(V8LayoutSets? Document, string? Error)?> _layoutSets;
    private readonly Lazy<ValueList<string>> _verifiedTaskFolders;

    internal TaskUiSettings(UpgradeApp files)
    {
        _files = files;
        UiPath = files.DirectoryExists(files.UiPath) ? files.UiPath : null;
        _layoutSets = new(() => ReadLayoutSets(files));
        // A retained mapping can describe a partial conversion. Reuse the same collision,
        // binding and copy checks against this revision, only if a later rule needs proof.
        _verifiedTaskFolders = new(() => new LayoutSetsToTaskUiMigrator(files).ReadLayoutPlan().VerifiedTaskFolders);
    }

    internal UpgradeApp App => _files;

    // One task or PDF pass may resolve many folders against the same retained v8 mapping.
    internal (V8LayoutSets? Document, string? Error)? LayoutSets => _layoutSets.Value;

    internal bool CanUseTaskFolder(string taskId) =>
        LayoutSets is null || _verifiedTaskFolders.Value.Contains(taskId, StringComparer.Ordinal);

    private static (V8LayoutSets? Document, string? Error)? ReadLayoutSets(UpgradeApp files)
    {
        if (files.Read(files.UiPath.Combine(AppPaths.LayoutSetsFileName)) is not { } file)
            return null;

        if (!file.TryDecodeUtf8(out var decoded))
            return (null, "invalid UTF-8 encoding");

        var document = V8LayoutSets.Parse(decoded.Text, out var error);
        return (document, document is null && error != default ? error.ToString() : null);
    }

    /// <summary>The app's ui folder; null when it has none.</summary>
    public AppPath? UiPath { get; }

    internal AppPath? FolderPath(string folder) =>
        UiPath is { } ui && ui.TryCombineSegment(folder, out var path) ? path : null;

    internal AppPath? SettingsPath(string folder) => FolderPath(folder)?.Combine(AppPaths.TaskSettingsFileName);

    internal AppPath? LayoutsPath(string folder) => FolderPath(folder)?.Combine(AppPaths.LayoutsFolderName);

    internal AppFile? Read(AppPath path) => _files.Read(path);

    /// <summary>A path as the upgrade reports it in evidence: repository-rooted, with forward slashes.</summary>
    public AppPath EvidencePath(AppPath path) => _files.EvidencePath(path);

    /// <summary>A path as the upgrade reports it in messages: repository-rooted, with forward slashes.</summary>
    public string DisplayPath(AppPath path) => _files.EvidencePath(path).Value;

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
        if (UiPath is not { } uiPath)
            return null;

        var owner = isTask ? $"task '{folderName}'" : $"layout set '{folderName}'";
        if (SettingsPath(folderName) is { } settingsPath && _files.Read(settingsPath) is { } settingsFile)
        {
            var settings = V9TaskSettingsDocument.Parse(settingsFile.Bytes);
            if (settings is null)
            {
                var evidencePath = EvidencePath(settingsFile.Path);
                findings?.Add(
                    UpgradeFinding.Warning(
                        "process.unreadableModelSettings",
                        $"{evidencePath.Value} is not valid JSON for task settings or has ambiguous declarations, "
                            + $"so the data model of {owner} was not read from it.",
                        [new(evidencePath, 0, "defaultDataType")]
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
            var evidencePath = EvidencePath(uiPath.Combine(AppPaths.LayoutSetsFileName));
            var diagnostic = mapping.Error ?? "invalid layout-sets.json";
            findings?.Add(
                UpgradeFinding.Warning(
                    "process.unreadableModelMapping",
                    $"{evidencePath.Value} is not valid JSON ({diagnostic}), so the data model of {owner} was not read from it.",
                    [new(evidencePath, 0, "sets")]
                )
            );
            return null;
        }

        var layout = isTask ? document.FirstForTask(folderName) : document.FirstWithId(folderName);
        return string.IsNullOrWhiteSpace(layout?.DataType) ? null : layout.DataType;
    }
}
