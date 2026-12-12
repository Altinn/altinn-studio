using System.Text.Json;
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
    public static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _projectFolder;
    private readonly Lazy<LayoutSetRevision?> _layoutSets;
    private readonly Lazy<ValueList<string>> _verifiedTaskFolders;

    internal TaskUiSettings(AppFiles files)
    {
        _projectFolder = files.Root;
        _layoutSets = new Lazy<LayoutSetRevision?>(files.ReadLayoutSets);
        // A retained mapping can describe a partial conversion. Reuse the same collision,
        // binding and copy checks against this revision, only if a later rule needs proof.
        _verifiedTaskFolders = new(() => new LayoutSetsToTaskUiMigrator(files).ReadLayoutPlan().VerifiedTaskFolders);
        var ui = AppFiles.UiDirectory(files.Root);
        UiFolder = Directory.Exists(ui) ? ui : null;
    }

    // One task or PDF pass may resolve many folders against the same retained v8 mapping.
    internal LayoutSetRevision? LayoutSets => _layoutSets.Value;

    internal bool CanUseTaskFolder(string taskId) =>
        LayoutSets is null || _verifiedTaskFolders.Value.Contains(taskId, StringComparer.Ordinal);

    internal static ProcessReadFailure MappingFailure(LayoutSetRevision mapping) =>
        mapping switch
        {
            { InvalidEncoding: true } => new(ProcessReadError.InvalidEncoding),
            { Diagnostic: { } diagnostic } => new(ProcessReadError.InvalidJson, diagnostic),
            _ => new(ProcessReadError.UnexpectedValue),
        };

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
        FindDataType(taskId, TaskUiOwner.Task, findings);

    /// <summary>
    /// The data model of the layout set <paramref name="layoutSetId"/>, as <see cref="FindDataTypeForTask"/> finds
    /// a task's: <c>defaultDataType</c> in the folder the layout-set migration named after the layout set, or else
    /// its <c>dataType</c> in layout-sets.json.
    /// </summary>
    public string? FindDataTypeForLayoutSet(string layoutSetId, List<UpgradeFinding>? findings = null) =>
        FindDataType(layoutSetId, TaskUiOwner.LayoutSet, findings);

    private string? FindDataType(string folderName, TaskUiOwner owner, List<UpgradeFinding>? findings)
    {
        if (UiFolder is not { } uiFolder)
            return null;

        var settingsFile = Path.Combine(uiFolder, folderName, AppPaths.TaskSettingsFileName);
        if (IsPlainFolderName(folderName) && File.Exists(settingsFile))
        {
            var settings = V9TaskSettingsDocument.Parse(File.ReadAllBytes(settingsFile));
            if (settings is null)
            {
                findings?.Add(
                    UpgradeFinding.Review(
                        "process.unreadableModelSettings",
                        new TaskUiModelIssue(owner),
                        folderName,
                        [new(DisplayPath(settingsFile), 0, "defaultDataType")]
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
            findings?.Add(
                UpgradeFinding.Review(
                    "process.unreadableModelMapping",
                    new TaskUiModelIssue(owner, MappingFailure(mapping)),
                    folderName,
                    [new(DisplayPath(Path.Combine(uiFolder, AppPaths.LayoutSetsFileName)), 0, "sets")]
                )
            );
            return null;
        }

        var layout = owner == TaskUiOwner.Task ? document.FirstForTask(folderName) : document.FirstWithId(folderName);
        return string.IsNullOrWhiteSpace(layout?.DataType) ? null : layout.DataType;
    }

    /// <summary>Whether a path built from <paramref name="name"/> stays a folder directly in the ui folder.</summary>
    public static bool IsPlainFolderName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\']) < 0;
}
