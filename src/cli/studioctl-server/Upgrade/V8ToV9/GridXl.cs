using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the width for the widest screens (<c>xl</c>) from the grid of every component of the layout pages. v9 has
/// no such size, and gives the widest screens the width a component has on large screens.
/// </summary>
internal sealed class GridXl : IMigration
{
    public string Id => "layouts.gridXl";
    public string Name => "Grid widths for the widest screens";
    public string CleanMessage => "No grid has a width for screen sizes that v9 does not know";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var (page, component, read, writeV8, _) in LayoutPages.V8(run.Open(pages)))
            {
                if (read.Grid is not { HasXl: true })
                    continue;

                writeV8.RemoveGridXl(component);
                run.Report(
                    Finding.Changed(
                        "layouts.gridXl",
                        $"Removed the width for the widest screens (xl) from the grid of '{read.Id}' in {page.Path}, which v9 does not read.",
                        [new Evidence(page.Path, component.Range.Start.Line, read.Id)]
                    )
                );
            }
        });
    }
}
