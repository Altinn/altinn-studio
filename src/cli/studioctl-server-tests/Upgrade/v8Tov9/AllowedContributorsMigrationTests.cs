using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class AllowedContributorsMigrationTests : IDisposable
{
    private static string MetadataPath => AppPaths.ProjectRelative(AppPaths.Metadata);

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<MigrationResult> Migrate()
    {
        var plan = AllowedContributorsMigration.Plan(
            await _app.Files.ReadMetadata(TestContext.Current.CancellationToken)
        );
        FileInstallation.ApplyAll(plan.Edits);
        return plan;
    }

    [Fact]
    public async Task RenamesThePropertyOnEveryDataType()
    {
        _app.Write(
            MetadataPath,
            """
            {
              "id": "ttd/app",
              "title": { "nb": "Mentions \"allowedContributers\": in a value" },
              "dataTypes": [
                { "id": "signatures", "allowedContributers": ["app:owned"] },
                {
                  "id": "receipt",
                  "allowedContributers"  : [ "org:ttd" ]
                },
                { "id": "model" }
              ]
            }
            """
        );

        var result = await Migrate();

        var after = _app.Read(MetadataPath);
        Assert.Contains("{ \"id\": \"signatures\", \"allowedContributors\": [\"app:owned\"] }", after);
        Assert.Contains("\"allowedContributors\"  : [ \"org:ttd\" ]", after);
        Assert.Contains("Mentions \\\"allowedContributers\\\": in a value", after);
        using var _ = JsonDocument.Parse(after);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("'signatures', 'receipt'", warning);
        Assert.False(result.RequiresManualFollowUp);
    }

    [Fact]
    public async Task ProposedRenameProtectsTheOriginalPermissionsAndTaskBindings()
    {
        const string original = """
            {"dataTypes":[{"id":"x","AllowedContributers":["org:test"],"taskIds":["A"]}]}
            """;
        _app.Write(MetadataPath, original);
        var plan = AllowedContributorsMigration.Plan(
            await _app.Files.ReadMetadata(TestContext.Current.CancellationToken)
        );

        Assert.Equal(original, _app.Read(MetadataPath));
        var change = Assert.Single(plan.Findings);
        Assert.Equal("metadata.renamedContributors", change.Code);
        Assert.Equal(UpgradeDisposition.Verified, change.Disposition);
        var item = Assert.Single(Assert.IsType<ContributorLists>(change.Detail).Items);
        Assert.Equal(new ContributorList(0, "x", 1, 0), item);
        var verify = Assert.Single(plan.Edits).AcceptsLaterRevision;
        Assert.NotNull(verify);
        Assert.True(
            verify("""{"schema":"v9","dataTypes":[{"id":"x","allowedContributors":["org:test"],"taskIds":["A"]}]}"""u8)
        );
        Assert.False(verify("""{"dataTypes":[{"id":"x","allowedContributors":[],"taskIds":["A"]}]}"""u8));
        Assert.False(verify("""{"dataTypes":[{"id":"x","allowedContributors":["org:test"],"taskIds":["B"]}]}"""u8));
    }

    [Fact]
    public async Task PreservesByteOrderMark()
    {
        _app.WriteBytes(
            MetadataPath,
            [
                0xEF,
                0xBB,
                0xBF,
                .. """{ "dataTypes": [{ "id": "a", "allowedContributers": ["app:owned"] }] }"""u8.ToArray(),
            ]
        );

        await Migrate();

        var after = _app.ReadBytes(MetadataPath);
        Assert.Equal([0xEF, 0xBB, 0xBF], after[..3]);
        Assert.Equal(
            """{ "dataTypes": [{ "id": "a", "allowedContributors": ["app:owned"] }] }""",
            System.Text.Encoding.UTF8.GetString(after[3..])
        );
    }

    [Fact]
    public async Task LeavesFileUnchangedWhenADataTypeHasBothSpellings()
    {
        var content = """
            {
              "dataTypes": [
                { "id": "a", "allowedContributers": ["org:ttd"], "allowedContributors": ["app:owned"] },
                { "id": "b", "allowedContributers": ["app:owned"] }
              ]
            }
            """;
        _app.Write(MetadataPath, content);

        var result = await Migrate();

        Assert.Equal(content, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Todos);
        Assert.Contains("'a'", todo);
        Assert.DoesNotContain("'b'", todo);
    }

    [Fact]
    public async Task RenamesOnlyThePropertyOnTheDataTypes()
    {
        // The data type's name is written with a JSON escape for the C, so a literal match on the text would find
        // only the properties outside the data types.
        const string escapedName = "allowed\\u0043ontributers";
        _app.Write(
            MetadataPath,
            $$"""
            {
              "dataTypes": [{ "id": "a", "{{escapedName}}": ["app:owned"] }],
              "custom": { "allowedContributers": [], "nested": [{ "allowedContributers": [] }] }
            }
            """
        );

        var result = await Migrate();

        Assert.Equal(
            """
            {
              "dataTypes": [{ "id": "a", "allowedContributors": ["app:owned"] }],
              "custom": { "allowedContributers": [], "nested": [{ "allowedContributers": [] }] }
            }
            """,
            _app.Read(MetadataPath)
        );
        Assert.Contains("'a'", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task ReportsNothingWhenThereIsNothingToRename()
    {
        var content = """{ "dataTypes": [{ "id": "a", "allowedContributors": ["app:owned"] }] }""";
        _app.Write(MetadataPath, content);

        var result = await Migrate();

        Assert.Equal(content, _app.Read(MetadataPath));
        Assert.Empty(result.Messages);
    }

    [Theory]
    [InlineData("AllowedContributors")]
    [InlineData("ALLOWEDCONTRIBUTERS")]
    public async Task ASecondSpellingIsNeverOverwritten(string alternate)
    {
        var original = $$"""
            {"dataTypes":[{"id":"a","allowedContributers":["first"],"{{alternate}}":["second"]}]}
            """;
        _app.Write(MetadataPath, original);
        var result = await Migrate();

        Assert.Equal(original, _app.Read(MetadataPath));
        Assert.True(result.RequiresManualFollowUp);
        var conflict = Assert.Single(result.Findings);
        Assert.Equal("metadata.conflictingContributors", conflict.Code);
        var names = Assert.Single(Assert.IsType<ContributorLists>(conflict.Detail).Items);
        Assert.Equal(2, names.CurrentNames + names.LegacyNames);
    }
}
