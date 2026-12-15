using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says which tasks of the process cannot be read. The migrations that go through the tasks leave out one they
/// cannot parse without a word, because this check is where a person is told.
/// </summary>
internal sealed class ProcessTasks : IMigration
{
    public string Id => "app.processTasks";
    public string Name => "Process tasks";
    public string CleanMessage => "Every task of the process can be read";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.ReadsSource(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Read(process) is not { } file)
                return;

            var v8 = new V8ProcessParser(file.Document);
            foreach (var task in file.Document.Tasks)
            {
                if (!v8.TryParse(task, out _, out var problem))
                    run.Report(Finding.Unreadable(file.Path, problem));
            }
        });
    }
}
