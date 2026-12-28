using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Says which tasks, sequence flows and exclusive gateways of the process cannot be read. The migrations that go
/// through them leave out one they cannot parse without a word, because this check is where a person is told.
/// </summary>
internal sealed class ProcessTasks : IMigration
{
    public string Id => "app.processTasks";
    public string Name => "Process tasks";
    public string CleanMessage => "Every task, sequence flow and exclusive gateway of the process can be read";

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

            // v8 reads the sequence flows and exclusive gateways as v9 does.
            var v9 = new V9ProcessParser(file.Document);
            foreach (var flow in file.Document.SequenceFlows)
            {
                if (!v9.TryParse(flow, out _, out var problem))
                    run.Report(Finding.Unreadable(file.Path, problem));
            }

            foreach (var gateway in file.Document.ExclusiveGateways)
            {
                if (!v9.TryParse(gateway, out _, out var problem))
                    run.Report(Finding.Unreadable(file.Path, problem));
            }
        });
    }

    internal static HashSet<string> ExclusiveGateways(FormsProcessDocument document)
    {
        var v9 = new V9ProcessParser(document);
        var gateways = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in document.ExclusiveGateways)
        {
            if (v9.TryParse(entry, out var gateway, out _))
                gateways.Add(gateway.Id);
        }

        return gateways;
    }
}
