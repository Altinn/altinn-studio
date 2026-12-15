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

    private Task<MigrationResult> Migrate() => TempAppFolder.ApplyAsync(RequiredIndicatorTextMigration.Plan(_app.Root));

    private static IEnumerable<UpgradeFinding> Removals(MigrationResult result) =>
        result.Findings.Where(finding => finding.Code == "layouts.requiredLabelsRemoved");

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task PreservesSpacesInsideValuesAndInputLineEndings(string newline)
    {
        const string path = "config/texts/resource.nb.json";
        var original = """
            {
              "resources": [
                {
                  "id": "appName",
                  "value": "A B"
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

        var result = await Migrate();

        Assert.Single(Removals(result));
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

        var result = await Migrate();

        Assert.Single(Removals(result));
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

        var result = await Migrate();

        var decision = Assert.Single(Removals(result));
        Assert.Empty(ReadResourceIds(_app.Read("config/texts/resource.nb.json")));
        Assert.Equal(UpgradeFindingKind.Warning, decision.Kind);
        Assert.Equal("App/config/texts/resource.nb.json", Assert.Single(decision.Evidence).Path);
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

        var result = await Migrate();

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

        var result = await Migrate();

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

        var result = await Migrate();

        Assert.Empty(Removals(result));
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("resource.nb.json", warning, StringComparison.Ordinal);
        Assert.Contains("not valid JSON", warning, StringComparison.Ordinal);
        Assert.Equal(malformed, _app.Read("config/texts/resource.nb.json"));
    }

    [Fact]
    public async Task ReturnsEmptyResultWhenThereIsNoTextsDirectory()
    {
        var result = await Migrate();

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

        var first = await Migrate();
        var bytesAfterFirst = _app.ReadBytes("config/texts/resource.nb.json");
        var second = await Migrate();

        Assert.Single(Removals(first));
        Assert.Equal("layouts.noRequiredLabels", Assert.Single(second.Findings).Code);
        Assert.True(bytesAfterFirst.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.Equal(bytesAfterFirst, _app.ReadBytes("config/texts/resource.nb.json"));
    }

    [Fact]
    public async Task RemovesRequiredLabelOverrideWhenPropertyNamesUsePascalCase()
    {
        const string path = "config/texts/resource.nb.json";
        _app.Write(
            path,
            """
            {
              "Language": "nb",
              "Resources": [
                { "Id": "form_filler.required_label", "Value": "(må fylles ut)" },
                { "Id": "appName", "Value": "Test" }
              ]
            }
            """
        );

        var result = await Migrate();

        var removal = Assert.Single(Removals(result));
        Assert.Contains("'(må fylles ut)'", removal.Message, StringComparison.Ordinal);
        var updated = _app.Read(path);
        Assert.DoesNotContain("form_filler.required_label", updated, StringComparison.Ordinal);
        Assert.Contains("\"appName\"", updated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WarnsAndSkipsWhenResourcesOrIdRepeatWithDifferentCasing()
    {
        const string path = "config/texts/resource.nb.json";
        const string content = """{"resources":[{"id":"form_filler.required_label","Id":"other","value":"*"}]}""";
        _app.Write(path, content);

        var result = await Migrate();

        Assert.Empty(Removals(result));
        var finding = Assert.Single(result.Findings);
        Assert.Equal("layouts.textInvalid", finding.Code);
        Assert.Equal(content, _app.Read(path));
    }

    [Fact]
    public async Task WarnsAndSkipsWhenValueRepeatsWithDifferentCasing()
    {
        const string path = "config/texts/resource.nb.json";
        const string content = """{"Resources":[{"Id":"form_filler.required_label","Value":"*","value":"Required"}]}""";
        _app.Write(path, content);

        var result = await Migrate();

        Assert.Empty(Removals(result));
        var finding = Assert.Single(result.Findings);
        Assert.Equal("layouts.textInvalid", finding.Code);
        Assert.Contains("'value'", finding.Message, StringComparison.Ordinal);
        Assert.Equal(content, _app.Read(path));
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
