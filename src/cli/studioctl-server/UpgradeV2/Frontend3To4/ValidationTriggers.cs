using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class ValidationTriggers : IMigration
{
    public string Id => "layouts.validationTriggers";
    public string Name => "Validation triggers";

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

                foreach (var component in parser.Components)
                {
                    var entry = component.Entry;
                    if (LayoutComponents.IsFormField(component.Type))
                    {
                        bool changed = v3.RemoveTriggers(entry);
                        if (component.ShowValidations is ["AllExceptRequired"])
                            changed |= v3.RemoveShowValidations(entry);
                        if (!changed)
                            continue;
                    }
                    else if (
                        component.Type == "RepeatingGroup"
                        && component.Triggers.Any(t => t is "validation" or "validateRow")
                    )
                    {
                        v3.RemoveTriggers(entry);
                        v4.ValidateOnSaveRow(entry);
                    }
                    else if (component.Type is "NavigationButtons" or "NavigationBar" && Pages(component) is { } scope)
                    {
                        v3.RemoveTriggers(entry);
                        if (component.Type == "NavigationButtons")
                            v4.ValidateOnNext(entry, scope);
                        else
                            v4.ValidateOnForward(entry, scope);
                    }
                    else
                        continue;
                    run.Report(
                        Finding.Changed(
                            Id,
                            $"Updated validation for '{component.Id}'.",
                            [LayoutComponents.At(page, component)]
                        )
                    );
                }
            }
        });
    }

    private static string? Pages(Frontend3LayoutComponent component)
    {
        var triggers = component.Triggers;
        if (triggers.Contains("validatePage"))
            return "current";
        if (triggers.Contains("validateAllPages"))
            return "all";
        return triggers.Contains("validateCurrentAndPreviousPages") ? "currentAndPrevious" : null;
    }
}
