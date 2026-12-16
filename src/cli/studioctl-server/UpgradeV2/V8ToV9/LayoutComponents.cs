using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says which components of the app's layout pages cannot be read. The migrations that go through the components
/// leave out one they cannot parse without a word, because this check is where a person is told.
/// </summary>
internal sealed class LayoutComponents : IMigration
{
    public string Id => "layouts.components";
    public string Name => "Layout components";
    public string CleanMessage => "Every component of the layout pages can be read";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.ReadsSource(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Read(pages))
            {
                var parser = new V8LayoutParser(page.Document);
                if (page.Document.Problems.Count == 0 && !parser.TryParsePage(out _, out var pageProblem))
                    run.Report(Finding.Unreadable(page.Path, pageProblem));
                foreach (var component in page.Document.Components)
                {
                    if (!parser.TryParse(component, out _, out var problem))
                        run.Report(Finding.Unreadable(page.Path, problem));
                }
            }
        });
    }
}
