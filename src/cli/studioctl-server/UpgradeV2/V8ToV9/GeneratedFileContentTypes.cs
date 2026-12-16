using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Adds the content type of each file a built-in task stores to the data type it stores it in, when that data type
/// allows only some content types and not that one. v8 wrote these files to storage without asking the data type. v9
/// refuses to store them, and the task fails. Designer for v8 could limit a payment receipt to application/json. A
/// data type that allows any content type is left as it is, since adding one would limit it.
/// </summary>
internal sealed class GeneratedFileContentTypes : IMigration
{
    private const string Pdf = "application/pdf";
    private const string Json = "application/json";

    public string Id => "app.generatedFileContentTypes";
    public string Name => "Content types for generated files";
    public string CleanMessage => "The data types for generated files accept their content types";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Reads(FormsAppFiles.Process);
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        migration.Runs(run =>
        {
            if (run.Read(process) is not { } tasks || run.Open(metadata) is not { } file)
                return;

            var stored = StoredFiles(tasks);
            if (stored.Count == 0)
                return;

            var v9 = new V9ApplicationMetadataParser(file.Document);
            var writeV9 = new V9ApplicationMetadataWriter(file.Edit);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dataType in file.Document.DataTypes)
            {
                // v9 stores the file in the first data type with the id.
                if (!v9.TryParse(dataType, out var read, out _) || !ids.Add(read.Id))
                    continue;
                if (read.AllowedContentTypes is not { Count: > 0 } allowed)
                    continue;

                var missing = stored
                    .Where(f => f.DataType == read.Id && !allowed.Contains(f.ContentType, StringComparer.Ordinal))
                    .GroupBy(f => f.ContentType, StringComparer.Ordinal)
                    .ToList();
                if (missing.Count == 0)
                    continue;

                writeV9.SetAllowedContentTypes(dataType, [.. allowed, .. missing.Select(m => m.Key)]);
                foreach (var added in missing)
                {
                    run.Report(
                        Finding.Changed(
                            "metadata.addedContentType",
                            $"Added {added.Key} to allowedContentTypes on data type '{read.Id}' in {file.Path}. v9 stores {Describe([.. added])} there, and refuses a file whose content type the data type does not allow.",
                            [new Evidence(file.Path, dataType.Range.Start.Line, read.Id), .. added.Select(f => f.Task)]
                        )
                    );
                }
            }
        });
    }

    private static List<StoredFile> StoredFiles(ReadFile<FormsProcessDocument> process)
    {
        var v9 = new V9ProcessParser(process.Document);
        var stored = new List<StoredFile>();
        foreach (var entry in process.Document.Tasks)
        {
            if (!v9.TryParse(entry, out var task, out _))
                continue;

            var where = new Evidence(process.Path, entry.Range.Start.Line, task.Id);
            if (task.PaymentReceiptDataType is { } receipt)
                stored.Add(new(receipt, Pdf, $"the receipt of payment task '{task.Id}'", where));
            if (task.SigningPdfDataType is { } signed)
                stored.Add(new(signed, Pdf, $"the PDF of signing task '{task.Id}'", where));
            if (task.SigneeStatesDataType is { } signees)
                stored.Add(new(signees, Json, $"the signee states of signing task '{task.Id}'", where));
            if (task.PdfDataType is { } pdf)
            {
                var what = task.TaskType == "subformPdf" ? "the PDFs of subform PDF" : "the PDF of PDF";
                stored.Add(new(pdf, Pdf, $"{what} service task '{task.Id}'", where));
            }
        }

        return stored;
    }

    private static string Describe(IReadOnlyList<StoredFile> files) =>
        files.Count == 1
            ? files[0].What
            : $"{string.Join(", ", files.Take(files.Count - 1).Select(f => f.What))} and {files[^1].What}";

    private sealed record StoredFile(string DataType, string ContentType, string What, Evidence Task);
}
