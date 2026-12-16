using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class GroupDescriptions : IMigration
{
    public string Id => "layouts.groupDescriptions";
    public string Name => "Group descriptions";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var parser = new Frontend3LayoutParser(page.Document);
                var v4 = new V8LayoutWriter(page.Edit);

                foreach (var component in parser.Components)
                {
                    var entry = component.Entry;
                    if (
                        component.Type is "Group" or "RepeatingGroup"
                        && v4.RenameTextResourceBinding(entry, "body", "description")
                    )
                        run.Report(
                            Finding.Changed(
                                Id,
                                $"Renamed the body binding of '{component.Id}' to description.",
                                [LayoutComponents.At(page, component)]
                            )
                        );
                }
            }
        });
    }
}
