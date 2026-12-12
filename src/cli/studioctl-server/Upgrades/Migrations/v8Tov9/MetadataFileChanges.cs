using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record ContributorLists(ValueList<ContributorList> Items) : UpgradeDetail;

internal sealed record ContributorList(int Index, string? DataTypeId, int LegacyNames, int CurrentNames);

internal sealed record GeneratedFiles(int DataTypeIndex, string ContentType, ValueList<V9GeneratedFile> Producers)
    : UpgradeDetail;

internal enum MetadataProblem
{
    InvalidEncoding,
    InvalidDocument,
    InvalidDataTypes,
    RepeatedDataTypes,
}

internal sealed record MetadataReadFailure(MetadataProblem Problem) : UpgradeDetail;

/// <summary>Verify metadata file permissions against the observed document, including a later edit to the file.</summary>
internal static class MetadataFileChanges
{
    internal static MigrationResult Unreadable(MetadataRevision source, string code)
    {
        var problem = source.Document switch
        {
            { HasDuplicateDataTypes: true } => MetadataProblem.RepeatedDataTypes,
            { HasInvalidDataTypes: true } => MetadataProblem.InvalidDataTypes,
            _ when source.InvalidEncoding => MetadataProblem.InvalidEncoding,
            _ => MetadataProblem.InvalidDocument,
        };
        return new MigrationResult(
            findings:
            [
                UpgradeFinding.Manual(
                    code,
                    new MetadataReadFailure(problem),
                    evidence: [new(source.Path.Value, 0, "dataTypes")]
                ),
            ]
        );
    }

    internal static MigrationResult Verify(
        MetadataRevision source,
        string text,
        IReadOnlyList<UpgradeFinding> findings,
        Func<FormsMetadata, bool> accepts
    )
    {
        var document = source.Document ?? throw new InvalidOperationException("An edit requires readable metadata.");
        bool Valid(FormsMetadata? candidate) =>
            candidate is not null && document.PreservesTaskBindings(candidate) && accepts(candidate);

        if (!Valid(FormsMetadata.Parse(text)))
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Failed(
                        "metadata.fileVerificationFailed",
                        evidence: [new(source.Path.Value, 0, "dataTypes")]
                    ),
                ]
            );
        }

        var edit = source.Replace(text) with { AcceptsLaterRevision = bytes => Valid(MetadataRevision.Parse(bytes)) };
        return new MigrationResult(findings: findings, edits: [edit]);
    }
}
