using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Pins the v9 cleanup of overrides of the required field marker text.
/// </summary>
public sealed class RequiredIndicatorTextMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private static IEnumerable<RequiredLabelOverrides> Removals(MigrationResult result) =>
        result.Findings.Select(finding => finding.Detail).OfType<RequiredLabelOverrides>();

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task PreservesUncommittedSpacesInsideValuesAndInputLineEndings(string newline)
    {
        const string path = "config/texts/resource.nb.json";
        var original = """
            {
              "resources": [
                {
                  "id": "appName",
                  "value": "AB"
                },
                {
                  "id": "description",
                  "value": "Description"
                },
                {
                  "id": "help",
                  "value": "Help"
                },
                {
                  "id": "form_filler.required_label",
                  "value": "*"
                }
              ]
            }

            """.ReplaceLineEndings(newline);
        _app.Write(path, original);
        _app.CommitEverything();
        _app.Write(path, original.Replace("AB", "A B", StringComparison.Ordinal));

        var result = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Single(Assert.Single(Removals(result)).Values);
        var updated = _app.Read(path);
        Assert.Contains("\"A B\"", updated, StringComparison.Ordinal);
        Assert.Equal(updated.ReplaceLineEndings(newline), updated);
        Assert.EndsWith(newline, updated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemovesRequiredLabelOverrideButKeepsDescriptionAndOtherTexts()
    {
        _app.Write(
            "config/texts/resource.nb.json",
            """
            {
              "language": "nb",
              "resources": [
                { "id": "appName", "value": "Søknad om støtte" },
                { "id": "form_filler.required_label", "value": "*" },
                { "id": "form_filler.required_description", "value": "Felt merket med * må fylles ut" },
                { "id": "general.optional", "value": "Frivillig" }
              ]
            }

            """
        );

        var result = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Single(Assert.Single(Removals(result)).Values);
        var content = _app.Read("config/texts/resource.nb.json");
        Assert.Equal(["appName", "form_filler.required_description", "general.optional"], ReadResourceIds(content));
        Assert.Contains("Søknad om støtte", content, StringComparison.Ordinal);
        Assert.EndsWith("\n", content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("(må fylles ut)")]
    public async Task RemovesEveryRequiredLabelOverrideAndNamesTheRemovedText(string value)
    {
        _app.Write(
            "config/texts/resource.nb.json",
            $$"""
            {
              "language": "nb",
              "resources": [{ "id": "form_filler.required_label", "value": "{{value}}" }]
            }
            """
        );

        var result = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Single(Assert.Single(Removals(result)).Values);
        Assert.Empty(ReadResourceIds(_app.Read("config/texts/resource.nb.json")));
        var decision = Assert.Single(result.Findings);
        Assert.Equal(UpgradeDisposition.Verified, decision.Disposition);
        Assert.Equal(UpgradeSeverity.Review, decision.Severity);
        Assert.Equal("App/config/texts/resource.nb.json", Assert.Single(decision.Evidence).Path);
        Assert.Equal(new RequiredLabelOverrides("form_filler.required_label", [value]), decision.Detail);
        Assert.DoesNotContain(value, JsonSerializer.Serialize(decision), StringComparison.Ordinal);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("resource.nb.json", warning, StringComparison.Ordinal);
        Assert.Contains($"'{value}'", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesFilesWithoutTheOverridesUntouched()
    {
        const string content = """
            {
              "language": "nb",
              "resources": [{ "id": "general.optional", "value": "Frivillig" }]
            }
            """;
        _app.Write("config/texts/resource.nb.json", content);

        var result = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Empty(Removals(result));
        Assert.Empty(result.Warnings);
        Assert.Equal(content, _app.Read("config/texts/resource.nb.json"));
    }

    [Fact]
    public async Task SkipsFilesWithCommentsAndWarns()
    {
        const string content = """
            {
              // Texts for the app
              "language": "nb",
              "resources": [{ "id": "form_filler.required_label", "value": "*" }]
            }
            """;
        _app.Write("config/texts/resource.nb.json", content);

        var result = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Empty(Removals(result));
        Assert.Equal("layouts.textComments", Assert.Single(result.Findings).Code);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("comments", warning, StringComparison.Ordinal);
        Assert.Equal(content, _app.Read("config/texts/resource.nb.json"));
    }

    [Fact]
    public async Task SkipsMalformedFilesAndWarnsInsteadOfFailing()
    {
        const string malformed = """
            { "language": "nb", "resources": [{ "id": "form_filler.required_label", "value": "*" }
            """;
        _app.Write("config/texts/resource.nb.json", malformed);

        var result = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Empty(Removals(result));
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("resource.nb.json", warning, StringComparison.Ordinal);
        Assert.Contains("not valid JSON", warning, StringComparison.Ordinal);
        Assert.Equal(malformed, _app.Read("config/texts/resource.nb.json"));
    }

    [Fact]
    public async Task ReturnsEmptyResultWhenThereIsNoTextsDirectory()
    {
        var result = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Empty(Removals(result));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task PreservesUtf8BomAndIsIdempotent()
    {
        const string content = """
            { "language": "nb", "resources": [{ "id": "form_filler.required_label", "value": "*" }] }

            """;
        var withBom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(content)).ToArray();
        _app.WriteBytes("config/texts/resource.nb.json", withBom);

        var first = await RequiredIndicatorTextMigration.Migrate(_app.Root);
        var bytesAfterFirst = _app.ReadBytes("config/texts/resource.nb.json");
        var second = await RequiredIndicatorTextMigration.Migrate(_app.Root);

        Assert.Single(Assert.Single(Removals(first)).Values);
        Assert.Equal("layouts.noRequiredLabels", Assert.Single(second.Findings).Code);
        Assert.True(bytesAfterFirst.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.Equal(bytesAfterFirst, _app.ReadBytes("config/texts/resource.nb.json"));
    }

    private static List<string> ReadResourceIds(string content)
    {
        using var _ = JsonDocument.Parse(content);
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(content));
        var resources = Assert.IsType<JsonArray>(root["resources"]);
        return resources
            .Select(entry =>
                Assert.IsAssignableFrom<JsonValue>(Assert.IsType<JsonObject>(entry)["id"]).GetValue<string>()
            )
            .ToList();
    }
}
