using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Carries the task of each data type from the <c>taskId</c> a v8 app reads to the <c>taskIds</c> a v9 app reads. A
/// data type whose list leaves out its v8 task is left to a person.
/// </summary>
internal sealed class DataTypeTaskIds : IMigration
{
    public string Id => "app.dataTypeTaskIds";
    public string Name => "Data type taskIds";
    public string CleanMessage => "No data type has a taskId";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        migration.Runs(run =>
        {
            if (run.Open(metadata) is not { } file)
                return;

            var v8 = new V8ApplicationMetadataParser(file.Document);
            var v9 = new V9ApplicationMetadataParser(file.Document);
            var writeV8 = new V8ApplicationMetadataWriter(file.Edit);
            var writeV9 = new V9ApplicationMetadataWriter(file.Edit);
            foreach (var dataType in file.Document.DataTypes)
            {
                if (
                    !v8.TryParse(dataType, out var before, out var problem)
                    || !v9.TryParse(dataType, out var after, out problem)
                )
                {
                    run.Report(Finding.Unreadable(file.Path, problem));
                    continue;
                }

                var where = new Evidence(file.Path, dataType.Range.Start.Line, before.Id);
                if (!TaskBinding.TryCarry(before, after, out var tasks))
                {
                    run.Report(
                        Finding.Manual(
                            "metadata.conflictingBinding",
                            $"Data type '{before.Id}' in {file.Path} has taskId '{before.TaskId}' and a taskIds that does not list it. Keep the tasks you mean in taskIds and remove taskId.",
                            [where]
                        )
                    );
                }
                else if (after.TaskIds is null && tasks is { } carried)
                {
                    writeV9.SetTaskIds(dataType, carried);
                    writeV8.RemoveTaskId(dataType);
                    run.Report(
                        Finding.Changed(
                            "metadata.convertTaskId",
                            $"Replaced taskId '{before.TaskId}' with taskIds on data type '{before.Id}' in {file.Path}. v9 reads only taskIds.",
                            [where]
                        )
                    );
                }
                else if (writeV8.RemoveTaskId(dataType))
                {
                    run.Report(
                        before.TaskId is null
                            ? Finding.Changed(
                                "metadata.emptyTaskId",
                                $"Removed the empty taskId from data type '{before.Id}' in {file.Path}. It bound the data type to no task.",
                                [where]
                            )
                            : Finding.Changed(
                                "metadata.redundantTaskId",
                                $"Removed taskId '{before.TaskId}' from data type '{before.Id}' in {file.Path}. Its taskIds lists that task, and v9 reads only taskIds.",
                                [where]
                            )
                    );
                }
            }
        });
    }
}
