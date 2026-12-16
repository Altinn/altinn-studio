using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says which calculations of the app cannot be read by the version their file is written for: a list as v9 reads it,
/// otherwise an object keyed by field as v8 reads it. A v9 app does not start when one of them cannot be read. The
/// migration that writes calculations as a list leaves a file with one it cannot parse without a word, because this
/// check is where a person is told.
/// </summary>
internal sealed class Calculations : IMigration
{
    public string Id => "app.calculations";
    public string Name => "Calculations";
    public string CleanMessage => "Every calculation can be read";

    public void Define(MigrationBuilder migration)
    {
        var calculations = migration.ReadsSource(FormsAppFiles.Calculations);
        migration.Runs(run =>
        {
            foreach (var file in run.Read(calculations))
            {
                var v8 = new V8CalculationsParser(file.Document);
                var v9 = new V9CalculationsParser(file.Document);
                var asList = v9.TryParseList(out _);
                foreach (var calculation in file.Document.Calculations)
                {
                    if (asList && !v9.TryParse(calculation, out _, out var inV9))
                        run.Report(Finding.Unreadable(file.Path, inV9));
                    else if (!asList && !v8.TryParse(calculation, out _, out var inV8))
                        run.Report(Finding.Unreadable(file.Path, inV8));
                }
            }
        });
    }
}
