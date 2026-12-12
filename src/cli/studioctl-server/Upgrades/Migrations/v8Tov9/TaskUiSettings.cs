using System.Text.Json;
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

    public TaskUiSettings(string projectFolder)
    {
        _projectFolder = projectFolder;
        var ui = AppFiles.UiDirectory(projectFolder);
        UiFolder = Directory.Exists(ui) ? ui : null;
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
        FindDataType(
            taskId,
            TaskUiOwner.Task,
            layoutSetsFile => FindLayoutSetForTask(layoutSetsFile, taskId)?.DataType,
            findings
        );

    /// <summary>
    /// The data model of the layout set <paramref name="layoutSetId"/>, as <see cref="FindDataTypeForTask"/> finds
    /// a task's: <c>defaultDataType</c> in the folder the layout-set migration named after the layout set, or else
    /// its <c>dataType</c> in layout-sets.json.
    /// </summary>
    public string? FindDataTypeForLayoutSet(string layoutSetId, List<UpgradeFinding>? findings = null) =>
        FindDataType(
            layoutSetId,
            TaskUiOwner.LayoutSet,
            layoutSetsFile => FindLayoutSet(layoutSetsFile, set => StringValue(set, "id") == layoutSetId)?.DataType,
            findings
        );

    private string? FindDataType(
        string folderName,
        TaskUiOwner owner,
        Func<string, string?> fromLayoutSets,
        List<UpgradeFinding>? findings
    )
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

        var layoutSetsFile = Path.Combine(uiFolder, AppPaths.LayoutSetsFileName);
        if (!File.Exists(layoutSetsFile))
            return null;

        try
        {
            return fromLayoutSets(layoutSetsFile);
        }
        catch (JsonException ex)
        {
            findings?.Add(
                UpgradeFinding.Review(
                    "process.unreadableModelMapping",
                    new TaskUiModelIssue(owner, ProcessReadFailure.From(ex)),
                    folderName,
                    [new(DisplayPath(layoutSetsFile), 0, "sets")]
                )
            );
            return null;
        }
    }

    /// <summary>Whether a path built from <paramref name="name"/> stays a folder directly in the ui folder.</summary>
    public static bool IsPlainFolderName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\']) < 0;

    /// <summary>
    /// The id and data model of the first layout set whose <c>tasks</c> include <paramref name="taskId"/>, which is
    /// the set the v8 frontend rendered the task with; null when no set does.
    /// </summary>
    public static (string? Id, string? DataType)? FindLayoutSetForTask(string layoutSetsFile, string taskId) =>
        FindLayoutSet(
            layoutSetsFile,
            set =>
                set.TryGetProperty("tasks", out var tasks)
                && tasks.ValueKind == JsonValueKind.Array
                && tasks.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == taskId)
        );

    /// <summary>The id and data model of the first layout set that <paramref name="matches"/>.</summary>
    private static (string? Id, string? DataType)? FindLayoutSet(string layoutSetsFile, Func<JsonElement, bool> matches)
    {
        using var layoutSets = JsonDocument.Parse(File.ReadAllText(layoutSetsFile), JsonOptions);
        if (
            layoutSets.RootElement.ValueKind != JsonValueKind.Object
            || !layoutSets.RootElement.TryGetProperty("sets", out var sets)
            || sets.ValueKind != JsonValueKind.Array
        )
        {
            return null;
        }

        foreach (var set in sets.EnumerateArray())
        {
            if (set.ValueKind == JsonValueKind.Object && StringValue(set, "id") is { } id && matches(set))
            {
                var dataType = set.TryGetProperty("dataType", out var dataTypeValue)
                    ? NonBlankString(dataTypeValue)
                    : null;
                return (id, dataType);
            }
        }

        return null;
    }

    private static string? StringValue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? NonBlankString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;
}
