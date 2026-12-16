using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Names the task types of the process that the app library does not have, so the app carries them out itself. An
/// instance stores the type of the task it is at, and the app finds what ends or abandons the task by that type. An
/// instance started under v8 cannot finish such a task if the class that carries it out gets another type when it is
/// moved to v9.
/// </summary>
internal sealed class CustomTaskTypes : IMigration
{
    public string Id => "app.customTaskTypes";
    public string Name => "Custom task types";
    public string CleanMessage => "No custom task types in the process";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Reads(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Read(process) is not { } file)
                return;

            var v9 = new V9ProcessParser(file.Document);
            var custom = new List<(string Type, string Id, Evidence Where)>();
            foreach (var task in file.Document.Tasks)
            {
                if (v9.TryParse(task, out var read, out _) && !V9BuiltInTaskTypes.IsBuiltIn(read.TaskType))
                    custom.Add((read.TaskType, read.Id, new Evidence(file.Path, task.Range.Start.Line, read.Id)));
            }

            if (custom.Count == 0)
                return;

            var types = custom
                .GroupBy(task => task.Type, StringComparer.Ordinal)
                .Select(type => $"'{type.Key}' ({string.Join(", ", type.Select(task => task.Id))})");
            run.Report(
                Finding.Warning(
                    "process.customTaskTypes",
                    $"The process in {file.Path} uses the custom task types {string.Join(", ", types)}. Instances started under v8 store the type of the task they are at, so keep the same Type when you move the class of each task to v9, or those instances cannot finish the task.",
                    [.. custom.Select(task => task.Where)]
                )
            );
        });
    }
}
