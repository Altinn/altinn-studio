using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says when the application metadata cannot be read as what a v9 app reads of itself: its id, and what it does with
/// an instance when the process ends. A v9 app does not start without an id that is its org and its name. The
/// migrations that read these leave the app as it is without a word, because this check is where a person is told.
/// </summary>
internal sealed class Application : IMigration
{
    public string Id => "app.application";
    public string Name => "Application";
    public string CleanMessage => "The id of the app, and what it does when a process ends, can be read";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.ReadsSource(FormsAppFiles.Metadata);
        migration.Runs(run =>
        {
            if (run.Read(metadata) is not { } file)
                return;

            if (!new V9ApplicationMetadataParser(file.Document).TryParseApplication(out _, out var problem))
                run.Report(Finding.Unreadable(file.Path, problem));
        });
    }
}
