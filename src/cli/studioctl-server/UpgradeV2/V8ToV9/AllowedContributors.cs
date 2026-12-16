using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves who may contribute to each data type from the misspelled <c>allowedContributers</c> that v8 reads to the
/// <c>allowedContributors</c> that the v9 schema accepts. v9 still reads both, and uses the misspelled list when it
/// lists anyone, so a data type whose two lists differ is left to a person: choosing one could change who may write.
/// </summary>
internal sealed class AllowedContributors : IMigration
{
    public string Id => "app.allowedContributors";
    public string Name => "allowedContributors spelling";
    public string CleanMessage => "No data type has allowedContributers";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        migration.Runs(run =>
        {
            if (run.Open(metadata) is not { } file)
                return;

            var v8 = new V8ApplicationMetadataParser(file.Document);
            var v9 = new V9ApplicationMetadataParser(file.Document);
            var writeV8 = new V8ApplicationMetadataWriter(file.Edit);
            var writeV9 = new V9ApplicationMetadataWriter(file.Edit);
            foreach (var dataType in file.Document.DataTypes)
            {
                if (!v8.TryParse(dataType, out var before, out _) || !v9.TryParse(dataType, out var after, out _))
                    continue;

                var where = new Evidence(file.Path, dataType.Range.Start.Line, before.Id);
                var legacy = before.AllowedContributors;
                var current = after.AllowedContributors;
                if (legacy is { Count: > 0 } listed && current is { } other && other != listed)
                {
                    run.Report(
                        Finding.Manual(
                            "metadata.conflictingContributors",
                            $"Data type '{before.Id}' in {file.Path} has allowedContributers and allowedContributors with different lists, and the app uses allowedContributers when it lists anyone. Keep the list you mean under allowedContributors and remove allowedContributers.",
                            [where]
                        )
                    );
                }
                else if (current is null && legacy is { } carried)
                {
                    writeV9.SetAllowedContributors(dataType, carried);
                    writeV8.RemoveAllowedContributors(dataType);
                    run.Report(
                        Finding.Changed(
                            "metadata.renamedContributors",
                            $"Renamed allowedContributers to allowedContributors on data type '{before.Id}' in {file.Path}, the spelling the application metadata schema accepts.",
                            [where]
                        )
                    );
                }
                else if (writeV8.RemoveAllowedContributors(dataType))
                {
                    run.Report(
                        legacy is { Count: > 0 }
                            ? Finding.Changed(
                                "metadata.redundantContributors",
                                $"Removed allowedContributers from data type '{before.Id}' in {file.Path}. Its allowedContributors lists the same contributors.",
                                [where]
                            )
                            : Finding.Changed(
                                "metadata.emptyContributors",
                                $"Removed the empty allowedContributers from data type '{before.Id}' in {file.Path}. The app reads allowedContributors when it lists no one.",
                                [where]
                            )
                    );
                }
            }
        });
    }
}
