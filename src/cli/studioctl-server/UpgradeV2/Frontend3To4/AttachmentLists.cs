using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class AttachmentLists : IMigration
{
    public string Id => "layouts.attachmentLists";
    public string Name => "Attachment lists";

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

                foreach (var component in parser.Components.OfType<Frontend3AttachmentList>())
                {
                    var entry = component.Entry;
                    bool removed = v3.RemoveIncludePdf(entry);
                    if (component.IncludePdf)
                        v4.IncludeDataType(entry, "ref-data-as-pdf");
                    else if (!component.HasDataTypes)
                        v4.IncludeDataType(entry, "current-task");
                    else if (!removed)
                        continue;
                    run.Report(
                        Finding.Changed(
                            Id,
                            $"Updated the data types shown in attachment list '{component.Id}'.",
                            [LayoutComponents.At(page, component)]
                        )
                    );
                }
            }
        });
    }
}
