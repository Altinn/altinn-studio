using System.Xml;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// v8 Designer could restrict a payment receipt to application/json. In v9 a missing content
/// type can fail the task after payment. Extend an existing restriction without adding a new one.
/// </summary>
internal static class GeneratedFileContentTypesMigration
{
    private const string ManualCheck =
        "make sure the allowedContentTypes of each data type the app stores a generated file in is empty or includes "
        + "the file's content type: application/pdf for a payment receipt, a signing PDF and ref-data-as-pdf, and "
        + "application/json for signee states.";

    internal static async Task<MigrationResult> Plan(UpgradeApp files, CancellationToken token)
    {
        if (
            await files.Read(AppPaths.Process, token) is not { } processFile
            || await files.Read(AppPaths.Metadata, token) is not { } source
        )
            return new MigrationResult();

        static MigrationResult UnreadableProcess(string reason) =>
            new(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.unreadableFileProducers",
                        $"Could not read {AppPaths.ProjectRelative(AppPaths.Process)} ({reason}); {ManualCheck}",
                        [new UpgradeEvidence(AppPaths.Process)]
                    ),
                ]
            );

        if (!processFile.TryDecodeUtf8(out var decoded))
            return UnreadableProcess("invalid UTF-8");

        FormsProcess process;
        try
        {
            process = FormsProcess.Parse(decoded.Text);
        }
        catch (XmlException error)
        {
            return UnreadableProcess(error.Message);
        }

        return Plan(source, [.. V9GeneratedFile.From(process)]);
    }

    private static MigrationResult Plan(AppFile source, ValueList<V9GeneratedFile> files)
    {
        if (files.Count == 0)
            return new MigrationResult();

        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        var validUtf8 = source.TryDecodeUtf8(out var decoded);
        var parsed = validUtf8 ? FormsApplicationMetadata.Parse(decoded.Text) : null;
        if (parsed is not { HasInvalidDataTypes: false, HasDuplicateDataTypes: false } document)
        {
            var reason = parsed switch
            {
                { HasDuplicateDataTypes: true } => "repeated dataTypes properties",
                { HasInvalidDataTypes: true } => "expected a dataTypes array",
                _ when !validUtf8 => "invalid UTF-8",
                _ => "expected a JSON object",
            };
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.unreadableContentTypes",
                        $"Could not read {file} ({reason}); {ManualCheck}",
                        [new(source.RelativePath, 0, "dataTypes")]
                    ),
                ]
            );
        }

        var ids = new DataTypeDeclarations(document);
        var additions = new ValueList<string>[document.DataTypes.Count];
        var findings = new List<UpgradeFinding>();
        var changed = false;
        foreach (var group in files.GroupBy(f => f.DataTypeId, StringComparer.Ordinal))
        {
            if (
                !ids.TryFindFirstIndex(group.Key, out var index)
                || document.DataTypes[index].ContentTypes is not { } allowed
            )
                continue;

            var site = new UpgradeEvidence(source.RelativePath, 0, $"dataTypes[{index}].allowedContentTypes");
            if (allowed.IsInvalid)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "metadata.invalidContentTypes",
                        $"Check allowedContentTypes on data type '{group.Key}' in {file}. Use a list of content types.",
                        [site]
                    )
                );
                continue;
            }
            if (allowed.Values.Count == 0)
                continue;

            var missing = new List<string>();
            foreach (var producers in group.GroupBy(f => f.ContentType, StringComparer.Ordinal))
            {
                if (allowed.Values.Contains(producers.Key, StringComparer.Ordinal))
                    continue;

                missing.Add(producers.Key);
                findings.Add(
                    UpgradeFinding.Warning(
                        "metadata.addedContentType",
                        $"Added {producers.Key} to allowedContentTypes on data type '{group.Key}' in {file}. v9 "
                            + $"stores {FileProducers([.. producers])} there, and refuses a file whose content type the data type "
                            + "does not allow.",
                        [site, new UpgradeEvidence(AppPaths.Process)]
                    )
                );
            }

            if (missing.Count > 0)
            {
                additions[index] = [.. missing];
                changed = true;
            }
        }

        if (!changed)
            return new MigrationResult(findings: findings);

        var text = document.AddAllowedContentTypes(additions);
        bool Valid(FormsApplicationMetadata? candidate) =>
            candidate is not null
            && document.PreservesTaskBindings(candidate)
            && document.HasAppendedContentTypes(candidate, additions);

        if (!Valid(FormsApplicationMetadata.Parse(text)))
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Failed(
                        "metadata.fileVerificationFailed",
                        $"The proposed change to {file} did not preserve the expected data type declarations.",
                        [new(source.RelativePath, 0, "dataTypes")]
                    ),
                ]
            );
        }

        var edit = source.ReplaceUtf8(text) with
        {
            AcceptsLaterRevision = bytes => Valid(MetadataEditor.ParseMetadata(bytes)),
        };
        return new MigrationResult(findings: findings, edits: [edit]);
    }

    private static string FileProducers(IReadOnlyList<V9GeneratedFile> producers)
    {
        static string Describe(V9GeneratedFile file)
        {
            var task = file.TaskId ?? "<unknown>";
            return file.Purpose switch
            {
                V9GeneratedFile.Kind.PaymentReceipt => $"the receipt of payment task '{task}'",
                V9GeneratedFile.Kind.SigningPdf => $"the PDF of signing task '{task}'",
                V9GeneratedFile.Kind.SigneeStates => $"the signee states of signing task '{task}'",
                V9GeneratedFile.Kind.Pdf => $"the PDF of PDF service task '{task}'",
                V9GeneratedFile.Kind.SubformPdf => $"the PDFs of subform PDF service task '{task}'",
                _ => throw new ArgumentOutOfRangeException(nameof(file)),
            };
        }

        return producers.Count == 1
            ? Describe(producers[0])
            : $"{string.Join(", ", producers.SkipLast(1).Select(Describe))} and {Describe(producers[^1])}";
    }
}
