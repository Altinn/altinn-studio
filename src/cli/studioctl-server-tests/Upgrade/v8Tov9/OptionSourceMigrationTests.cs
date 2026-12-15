using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class OptionSourceMigrationTests : IDisposable
{
    private const string LayoutPath = "ui/Task_1/layouts/Side1.json";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<OptionSourceMigrationResult> Migrate(string component)
    {
        _app.Write(LayoutPath, $$"""{ "data": { "layout": [{{component}}] } }""");
        return await _app.ApplyLayouts(OptionSourceMigration.Apply);
    }

    private string Component() => JsonNode.Parse(_app.Read(LayoutPath))?["data"]?["layout"]?[0]?.ToJsonString() ?? "";

    [Theory]
    [InlineData(
        """{"id":"a","type":"RadioButtons","optionsId":"yesNo","options":[]}""",
        """{"id":"a","type":"RadioButtons","optionsId":"yesNo"}"""
    )]
    [InlineData(
        """{"id":"a","type":"Dropdown","optionsId":"","options":[{"value":"1","label":"one"}]}""",
        """{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}]}"""
    )]
    [InlineData(
        """{"id":"a","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"},"optionsId":""}""",
        """{"id":"a","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"}}"""
    )]
    [InlineData(
        """{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}],"secure":true}""",
        """{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}]}"""
    )]
    public async Task KeepsTheSourceAppFrontendUsesWhenTheOtherIsEmpty(string before, string after)
    {
        var result = await Migrate(before);

        Assert.Equal(after, Component());
        Assert.Empty(result.Report.Findings);
    }

    [Fact]
    public async Task WarnsWhenItRemovesACodeListThatSourceOverrode()
    {
        var result = await Migrate(
            """{"id":"jobs","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"},"optionsId":"jobs","secure":true}"""
        );

        Assert.Equal(
            """{"id":"jobs","type":"Checkboxes","source":{"group":"g","label":"l","value":"g[{0}].v"}}""",
            Component()
        );
        var warning = Assert.Single(result.Report.Warnings);
        Assert.Contains("jobs", warning, StringComparison.Ordinal);
        Assert.Contains("used source", warning, StringComparison.Ordinal);
        Assert.Contains("removed optionsId", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WarnsWhenItRemovesOptionsThatOptionsIdOverrode()
    {
        var result = await Migrate(
            """{"id":"a","type":"Dropdown","optionsId":"list","options":[{"value":"1","label":"one"}]}"""
        );

        Assert.Equal("""{"id":"a","type":"Dropdown","optionsId":"list"}""", Component());
        Assert.Contains("removed options", Assert.Single(result.Report.Warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":"list","secure":true}""")]
    [InlineData("""{"id":"a","type":"Dropdown","options":[{"value":"1","label":"one"}],"secure":false}""")]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":"list","options":null}""")]
    [InlineData("""{"id":"a","type":"Input"}""")]
    public async Task LeavesAComponentWithOneSource(string component)
    {
        var result = await Migrate(component);

        Assert.Equal(0, result.PropertiesRemoved);
        Assert.Equal(component, Component());
    }

    [Fact]
    public async Task ChangesNothingTheSecondTime()
    {
        await Migrate("""{"id":"a","type":"RadioButtons","optionsId":"yesNo","options":[]}""");
        var second = await _app.ApplyLayouts(OptionSourceMigration.Apply);

        Assert.Equal(0, second.FilesChanged);
    }
}
