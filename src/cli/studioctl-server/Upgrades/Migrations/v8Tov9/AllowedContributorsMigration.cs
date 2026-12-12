using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// v9 still prefers a nonempty legacy list. The schema accepts only the corrected spelling.
/// Choosing between multiple declarations could silently change who can contribute.
/// </summary>
internal static class AllowedContributorsMigration
{
    internal static MigrationResult Plan(MetadataRevision? source)
    {
        if (source is null)
            return new MigrationResult();

        if (source.Document is not { HasInvalidDataTypes: false, HasDuplicateDataTypes: false } document)
            return MetadataFileChanges.Unreadable(source, "metadata.unreadableContributors");

        var lists = new List<ContributorList>();
        for (int index = 0; index < document.DataTypes.Count; index++)
        {
            var type = document.DataTypes[index];
            var legacy = type.Contributors.Count(property => property.IsLegacy);
            if (legacy > 0)
                lists.Add(new(index, type.Id, legacy, type.Contributors.Count - legacy));
        }
        if (lists.Count == 0)
            return new MigrationResult();

        UpgradeEvidence At(ContributorList list) =>
            new(source.Path.Value, 0, $"dataTypes[{list.Index}].{ContributorDeclaration.LegacyName}");

        var text = document.RenameLegacyContributors();
        if (text is null)
        {
            var conflicts = lists.Where(l => l.LegacyNames + l.CurrentNames > 1).ToList();
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.conflictingContributors",
                        new ContributorLists([.. conflicts]),
                        evidence: [.. conflicts.Select(At)]
                    ),
                ]
            );
        }

        var changed = UpgradeFinding.Changed(
            "metadata.renamedContributors",
            new ContributorLists([.. lists]),
            evidence: [.. lists.Select(At)]
        ) with
        {
            Severity = UpgradeSeverity.Review,
        };
        return MetadataFileChanges.Verify(source, text, [changed], document.HasRenamedContributors);
    }
}
