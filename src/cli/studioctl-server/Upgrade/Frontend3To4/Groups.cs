using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal sealed class Groups : IMigration
{
    public string Id => "layouts.groups";
    public string Name => "Group appearance";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            foreach (var (component, evidence, _, v3, v4) in LayoutPages.Frontend3<Frontend3Group>(run.Open(pages)))
            {
                var entry = component.Entry;
                if (component.Repeats != false)
                    continue;

                if (component.HasGroupReference)
                {
                    v3.RemoveComponent(entry);
                    run.Report(Finding.Changed("layouts.removedPanel", $"Removed group '{component.Id}'.", [evidence]));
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
        });
    }
}
