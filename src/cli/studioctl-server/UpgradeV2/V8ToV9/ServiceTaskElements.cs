using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Writes each task whose type the app carries out by itself as a <c>bpmn:serviceTask</c>. v8 read a
/// <c>bpmn:task</c> of such a type as the same task. v9 does not start an app that has one. A task of a type the app
/// library does not know is left as it is, since the process does not say how the app carries it out.
/// </summary>
internal sealed class ServiceTaskElements : IMigration
{
    public string Id => "app.serviceTaskElements";
    public string Name => "Service task elements";
    public string CleanMessage => "No service task is written as a bpmn:task";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Edits(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Open(process) is not { } file)
                return;

            var v8 = new V8ProcessParser(file.Document);
            var writeV9 = new V9ProcessWriter(file.Edit);
            foreach (var task in file.Document.Tasks)
            {
                if (
                    !v8.TryParse(task, out var before, out _)
                    || before is not { Element: ProcessTaskElement.Task, TaskType: { } type }
                    || !V9BuiltInTaskTypes.ServiceTasks.Contains(type)
                )
                    continue;

                writeV9.SetElement(task, ProcessTaskElement.ServiceTask);
                run.Report(
                    Finding.Changed(
                        "process.serviceTaskElement",
                        $"Wrote task '{before.Id}' in {file.Path}, which has the task type {type}, as a bpmn:serviceTask. v9 does not start with it as a bpmn:task.",
                        [new Evidence(file.Path, task.Range.Start.Line, before.Id)]
                    )
                );
            }
        });
    }
}
