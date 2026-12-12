using System.Text;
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
    internal static async Task<MigrationResult> Plan(AppFiles files, CancellationToken token)
    {
        if (
            AppFiles.Find(files.Root, AppPaths.Process) is not { } path
            || await files.ReadMetadata(token) is not { } source
        )
            return new MigrationResult();

        FormsProcess process;
        try
        {
            process = FormsProcess.Parse(Utf8TextFile.Decode(await File.ReadAllBytesAsync(path, token)).Text);
        }
        catch (Exception error) when (error is DecoderFallbackException or XmlException)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.unreadableFileProducers",
                        ProcessReadFailure.From(error),
                        evidence: [ProcessEvidence.Document]
                    ),
                ]
            );
        }

        return Plan(source, [.. V9GeneratedFile.From(process)]);
    }

    private static MigrationResult Plan(MetadataRevision source, ValueList<V9GeneratedFile> files)
    {
        if (files.Count == 0)
            return new MigrationResult();

        if (source.Document is not { HasInvalidDataTypes: false, HasDuplicateDataTypes: false } document)
            return MetadataFileChanges.Unreadable(source, "metadata.unreadableContentTypes");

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

            var site = new UpgradeEvidence(source.Path.Value, 0, $"dataTypes[{index}].allowedContentTypes");
            if (allowed.IsInvalid)
            {
                findings.Add(
                    UpgradeFinding.Manual("metadata.invalidContentTypes", subject: group.Key, evidence: [site])
                );
                continue;
            }
            if (allowed.Values.Count == 0)
                continue;

            var missing = new List<string>();
            foreach (var producers in group.GroupBy(file => file.ContentType, StringComparer.Ordinal))
            {
                if (allowed.Values.Contains(producers.Key, StringComparer.Ordinal))
                    continue;

                missing.Add(producers.Key);
                findings.Add(
                    UpgradeFinding.Changed(
                        "metadata.addedContentType",
                        new GeneratedFiles(index, producers.Key, [.. producers]),
                        group.Key,
                        [site, ProcessEvidence.Document]
                    ) with
                    {
                        Severity = UpgradeSeverity.Review,
                    }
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

        return MetadataFileChanges.Verify(
            source,
            document.AddAllowedContentTypes(additions),
            findings,
            candidate => document.HasAppendedContentTypes(candidate, additions)
        );
    }
}
