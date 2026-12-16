using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Makes every file upload with tags one that v9 shows. v9 has no <c>FileUploadWithTag</c>: its <c>FileUpload</c>
/// lets the person tag each file, from the same options and with the same texts.
/// </summary>
internal sealed class FileUploadsWithTags : IMigration
{
    private const string OldType = "FileUploadWithTag";
    private const string NewType = "FileUpload";

    public string Id => "layouts.fileUploadsWithTags";
    public string Name => "File uploads with tags";
    public string CleanMessage => "Every file upload with tags is one that v9 shows";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var v8 = new V8LayoutParser(page.Document);
                var v9 = new V9LayoutWriter(page.Edit);
                foreach (var component in page.Document.Components)
                {
                    if (!v8.TryParse(component, out var read, out _) || read.Type != OldType)
                        continue;

                    v9.SetType(component, NewType);
                    run.Report(
                        Finding.Changed(
                            "layouts.fileUploadType",
                            $"Changed the type of '{read.Id}' in {page.Path} from {OldType} to {NewType}.",
                            [new Evidence(page.Path, component.Range.Start.Line, read.Id)]
                        )
                    );
                }
            }
        });
    }
}
