using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says which text resources of the app cannot be read. The migrations that go through the text resources leave out
/// one they cannot parse without a word, because this check is where a person is told.
/// </summary>
internal sealed class TextResources : IMigration
{
    public string Id => "app.textResources";
    public string Name => "Text resources";
    public string CleanMessage => "Every text resource can be read";

    public void Define(MigrationBuilder migration)
    {
        var texts = migration.ReadsSource(FormsAppFiles.TextResources);
        migration.Runs(run =>
        {
            foreach (var file in run.Read(texts))
            {
                var parser = new FormsTextResourcesParser(file.Document);
                foreach (var resource in file.Document.Resources)
                {
                    if (!parser.TryParse(resource, out _, out var problem))
                        run.Report(Finding.Unreadable(file.Path, problem));
                }
            }
        });
    }
}
