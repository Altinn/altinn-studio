using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes <c>showBackButton: true</c> from navigation buttons. v8 shows the back button only when told to, and v9
/// shows it unless told not to, so there it says nothing.
/// </summary>
internal sealed class BackButtons : IMigration
{
    public string Id => "layouts.backButtons";
    public string Name => "Back buttons";
    public string CleanMessage => "No navigation buttons say what v9 does without being told";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var (page, component, read, _, v9) in LayoutPages.V8(run.Open(pages)))
            {
                if (read is not V8NavigationButtons { ShowBackButton: true } buttons)
                    continue;

                v9.ShowBackButton(component);
                run.Report(
                    Finding.Changed(
                        "layouts.showBackButton",
                        $"Removed showBackButton from '{buttons.Id}' in {page.Path}, which shows the back button in v9 without it.",
                        [new Evidence(page.Path, component.Range.Start.Line, buttons.Id)]
                    )
                );
            }
        });
    }
}
