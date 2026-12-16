using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class Groups : IMigration
{
    public string Id => "layouts.groups";
    public string Name => "Group appearance";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var parser = new Frontend3LayoutParser(page.Document);
                var v3 = new Frontend3LayoutWriter(page.Edit);
                var v4 = new V8LayoutWriter(page.Edit);

                foreach (var component in parser.Components.OfType<Frontend3Group>())
                {
                    var entry = component.Entry;
                    if (component.Repeats != false)
                        continue;
                    var evidence = LayoutComponents.At(page, component);
                    if (component.HasGroupReference)
                    {
                        v3.RemoveComponent(entry);
                        run.Report(
                            Finding.Changed("layouts.removedPanel", $"Removed group '{component.Id}'.", [evidence])
                        );
                        run.Report(
                            Finding.Warning(
                                "layouts.groupReference",
                                $"Frontend 4 cannot display a panel with groupReference. Removed group '{component.Id}' and kept its children.",
                                [evidence]
                            )
                        );
                        continue;
                    }
                    bool changed = v3.RemoveMaxCount(entry);
                    changed |= v3.RemovePanel(entry);
                    changed |= v3.RemoveShowGroupingIndicator(entry);
                    if (!changed)
                        continue;
                    if (component.ShowGroupingIndicator || component.HasPanel)
                        v4.SetGroupingIndicator(entry, component.ShowGroupingIndicator ? "indented" : "panel");
                    run.Report(Finding.Changed(Id, $"Updated the settings for group '{component.Id}'.", [evidence]));
                }
            }
        });
    }
}
