using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>An absent UI model gives no preference. An unreadable one may conflict with another task's model.</summary>
internal readonly record struct TaskUiModel(string? DataTypeId, Evidence? Problem = null)
{
    public static TaskUiModel FromLayoutSets(ReadFile<FormsLayoutSetsDocument> file, string taskId)
    {
        var parser = new V8LayoutSetsParser(file.Document);
        foreach (var entry in file.Document.Sets)
        {
            if (!parser.TryParse(entry, out var set, out var problem))
                return Unreadable(file.Path, problem);
            if (set.Tasks.Contains(taskId))
                return FromId(set.DataType);
        }

        return default;
    }

    public static TaskUiModel FromFolder(AppPath path, FormsUiSettingsDocument document) =>
        new V9UiSettingsParser(document).TryParse(out var settings, out var problem)
            ? FromId(settings.DefaultDataType)
            : Unreadable(path, problem);

    private static TaskUiModel Unreadable(AppPath path, AppFileProblem problem) =>
        new(null, new Evidence(path, problem.Range.Start.Line, problem.Path));

    private static TaskUiModel FromId(string? id) => string.IsNullOrWhiteSpace(id) ? default : new(id);
}
