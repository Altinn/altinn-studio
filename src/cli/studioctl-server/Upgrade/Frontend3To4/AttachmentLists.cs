using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal sealed class AttachmentLists : IMigration
{
    public string Id => "layouts.attachmentLists";
    public string Name => "Attachment lists";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            foreach (
                var (component, evidence, _, v3, v4) in LayoutPages.Frontend3<Frontend3AttachmentList>(run.Open(pages))
            )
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
                        [evidence]
                    )
                );
            }
        });
    }
}
