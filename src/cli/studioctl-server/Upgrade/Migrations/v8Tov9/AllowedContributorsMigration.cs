using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// v9 still prefers a nonempty legacy list. The schema accepts only the corrected spelling.
/// Choosing between multiple declarations could silently change who can contribute.
/// </summary>
internal static class AllowedContributorsMigration
{
    internal static MigrationResult Plan(AppFile? source)
    {
        if (source is null)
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
                        "metadata.unreadableContributors",
                        $"Could not read {file} ({reason}); rename any {ContributorDeclaration.LegacyName} property to {ContributorDeclaration.Name} manually.",
                        [new(source.RelativePath, 0, "dataTypes")]
                    ),
                ]
            );
        }

        var lists = new List<(int Index, string? DataTypeId, int LegacyNames, int CurrentNames)>();
        for (int index = 0; index < document.DataTypes.Count; index++)
        {
            var type = document.DataTypes[index];
            var legacy = type.Contributors.Count(property => property.IsLegacy);
            if (legacy > 0)
                lists.Add((index, type.Id, legacy, type.Contributors.Count - legacy));
        }
        if (lists.Count == 0)
            return new MigrationResult();

        UpgradeEvidence At((int Index, string? DataTypeId, int LegacyNames, int CurrentNames) list) =>
            new(source.RelativePath, 0, $"dataTypes[{list.Index}].{ContributorDeclaration.LegacyName}");

        static string ContributorIds(
            IEnumerable<(int Index, string? DataTypeId, int LegacyNames, int CurrentNames)> items
        ) => string.Join(", ", items.Select(item => $"'{item.DataTypeId ?? "<unknown>"}'"));

        var text = document.RenameLegacyContributors();
        if (text is null)
        {
            var conflicts = lists.Where(l => l.LegacyNames + l.CurrentNames > 1).ToList();
            var message =
                $"Left {file} unchanged: data type(s) {ContributorIds(conflicts)} "
                + (
                    conflicts.All(x => x.CurrentNames > 0)
                        ? $"have both {ContributorDeclaration.LegacyName} and {ContributorDeclaration.Name}"
                        : "have repeated contributor lists"
                )
                + $", and the app uses {ContributorDeclaration.LegacyName} when it is not empty. Keep the list you want under {ContributorDeclaration.Name}, remove "
                + $"{ContributorDeclaration.LegacyName} and re-run the upgrade.";
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Warning("metadata.conflictingContributors", message, [.. conflicts.Select(At)]),
                ]
            );
        }

        bool Valid(FormsApplicationMetadata? candidate) =>
            candidate is not null
            && document.PreservesTaskBindings(candidate)
            && document.HasRenamedContributors(candidate);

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

        var changed = UpgradeFinding.Warning(
            "metadata.renamedContributors",
            $"Renamed {ContributorDeclaration.LegacyName} to {ContributorDeclaration.Name} on data type(s) {ContributorIds(lists)} in {file}, the spelling the "
                + "application metadata schema accepts.",
            [.. lists.Select(At)]
        );
        var edit = source.ReplaceUtf8(text) with
        {
            AcceptsLaterRevision = bytes => Valid(MetadataEditor.ParseMetadata(bytes)),
        };
        return new MigrationResult(findings: [changed], edits: [edit]);
    }
}
