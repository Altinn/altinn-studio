using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal sealed class LikertScales : IMigration
{
    public string Id => "layouts.likertScales";
    public string Name => "Likert scales";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            foreach (
                var (component, evidence, parser, v3, v4) in LayoutPages.Frontend3<Frontend3LayoutComponent>(
                    run.Open(pages)
                )
            )
            {
                var entry = component.Entry;

                if (component.IsLikertAnswer)
                {
                    v3.RemoveComponent(entry);
                    run.Report(
                        Finding.Changed(
                            "layouts.likertAnswer",
                            $"Removed the separate Likert answer '{component.Id}'.",
                            [evidence]
                        )
                    );
                    continue;
                }
                if (component is not Frontend3Group { IsLikert: true } group)
                    continue;
                if (!parser.TryParseLikert(group, out var scale, out var problem))
                {
                    string reason = problem.Path switch
                    {
                        var path when path.EndsWith("/group", StringComparison.Ordinal) =>
                            "The group has no dataModelBindings.group.",
                        var path when path.EndsWith("/children", StringComparison.Ordinal) =>
                            "Expected children to contain a single component id.",
                        var path when path.EndsWith("/children/0", StringComparison.Ordinal) =>
                            $"Could not find answer component '{group.SingleChildId}' on this page.",
                        _ => "The answer component has no dataModelBindings.simpleBinding.",
                    };
                    run.Report(
                        Finding.Warning(
                            "layouts.invalidLikert",
                            $"Could not convert Likert group '{group.Id}'. {reason}",
                            [evidence]
                        )
                    );
                    continue;
                }
                v3.RemoveGroup(entry);
                v4.SetLikert(entry, scale);
                v3.SetLikertTriggers(entry, scale);
                run.Report(
                    Finding.Changed(Id, $"Combined group '{group.Id}' and its answer into a Likert scale.", [evidence])
                );
            }
        });
    }
}
