using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Gives a task type to each task of the process that has none. v8 ran such a task and did nothing when it started or
/// ended. v9 does not start an app that has one. A task that v7 read as a data task becomes a data task, which also
/// does nothing when it starts or ends. Any other task without a type is left to a person, since nothing in the
/// process says what it is.
/// </summary>
internal sealed class LegacyTaskTypes : IMigration
{
    private const string Data = "data";

    public string Id => "app.legacyTaskTypes";
    public string Name => "Tasks without a task type";
    public string CleanMessage => "Every task has a task type";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Edits(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Open(process) is not { } file)
                return;

            var v7 = new V7ProcessParser(file.Document);
            var v8 = new V8ProcessParser(file.Document);
            var writeV9 = new V9ProcessWriter(file.Edit);
            foreach (var task in file.Document.Tasks)
            {
                if (!v8.TryParse(task, out var before, out _) || before.TaskType is not null)
                    continue;

                var where = new Evidence(file.Path, task.Range.Start.Line, before.Id);
                if (before.Element == ProcessTaskElement.Task && v7.TaskType(task) == Data)
                {
                    writeV9.SetTaskType(task, Data);
                    run.Report(
                        Finding.Changed(
                            "process.legacyDataTaskType",
                            $"Gave task '{before.Id}' in {file.Path} the task type data, which is what it was in v7. v8 ran it with no type, and v9 does not start with a task that has none. In v9 a user with write access can move an instance on from a data task, which v8 refused for this task. Check that data is the type you want.",
                            [where],
                            needsReview: true
                        )
                    );
                }
                else
                {
                    run.Report(
                        Finding.Manual(
                            "process.untypedTask",
                            $"Task '{before.Id}' in {file.Path} has no altinn:taskType, and v9 does not start with a task that has none. Give it one in its bpmn:extensionElements, such as data for a task where users fill in a form.",
                            [where]
                        )
                    );
                }
            }
        });
    }
}
