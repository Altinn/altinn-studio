using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class ComponentProperties : IMigration
{
    public string Id => "layouts.componentProperties";
    public string Name => "Obsolete component properties";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var parser = new Frontend3LayoutParser(page.Document);
                var v3 = new Frontend3LayoutWriter(page.Edit);

                foreach (var component in parser.Components)
                {
                    var entry = component.Entry;
                    Record(v3.RemoveComponentType(entry), "componentType");
                    Record(v3.RemoveTriggers(entry), "triggers");
                    Record(v3.RemoveTextResourceId(entry), "textResourceId");
                    Record(v3.RemoveCustomType(entry), "customType");
                    Record(v3.RemoveDescription(entry), "description");
                    Record(v3.RemovePageRef(entry), "pageRef");
                    if (!LayoutComponents.IsFormField(component.Type))
                    {
                        Record(v3.RemoveRequired(entry), "required");
                        Record(v3.RemoveReadOnly(entry), "readOnly");
                        if (component.Type != "RepeatingGroup")
                            Record(v3.RemoveDataModelBindings(entry), "dataModelBindings");
                    }
                    else if (component.Type is "FileUpload" or "FileUploadWithTag" && component.HasEmptyBindings)
                        Record(v3.RemoveDataModelBindings(entry), "dataModelBindings");
                    if (component.Type is "Paragraph" or "Panel")
                        Record(v3.RemoveSize(entry), "size");
                    if (component.Type == "NavigationBar")
                        Record(v3.RemoveTextResourceBindings(entry), "textResourceBindings");

                    void Record(bool changed, string name)
                    {
                        if (changed)
                            run.Report(
                                Finding.Changed(
                                    Id,
                                    $"Removed {name} from '{component.Id}'.",
                                    [LayoutComponents.At(page, component)]
                                )
                            );
                    }
                }
            }
        });
    }
}
