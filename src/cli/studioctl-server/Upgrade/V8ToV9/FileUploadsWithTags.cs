using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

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
            foreach (var (page, component, read, _, v9) in LayoutPages.V8(run.Open(pages)))
            {
                if (read.Type != OldType)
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
        });
    }
}
