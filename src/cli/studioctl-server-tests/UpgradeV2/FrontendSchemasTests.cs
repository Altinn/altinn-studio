using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class FrontendSchemasTests
{
    private const string Text = "App/config/texts/other.json";

    private static TestApp App() =>
        TestApp.Empty().WithFile(AppPaths.Metadata, "{}").WithFile(AppPaths.LayoutSets, "{}").WithFile(Text, "{}");

    [Fact]
    public async Task WritesAllSixSchemasFirstAndLeavesOtherFilesAlone()
    {
        var paths = new Dictionary<string, string>
        {
            [AppPaths.Metadata] = "application/application-metadata",
            [Text] = "text-resources/text-resources",
            [AppPaths.LayoutSets] = "layout/layout-sets",
            [AppPaths.Footer] = "layout/footer",
            ["App/ui/a/Settings.json"] = "layout/layoutSettings",
            ["App/ui/a/layouts/p.json"] = "layout/layout",
        };
        var app = App()
            .WithFile("App/ui/a/layouts/nested/p.json", "{}")
            .WithFile("App/ui/a/RuleConfiguration.json", "{}");
        foreach (var path in paths.Keys)
            app = app.WithFile(path, """{"a":1,"$schema":"old","nested":{"$schema":"keep"}}""");
        var run = await UpgradeRun.Of(app, new FrontendSchemas());
        Assert.Equal(6, run.Findings.Count());
        foreach (var (path, schema) in paths)
        {
            using var file = JsonDocument.Parse(run.Text(path));
            Assert.Equal("$schema", file.RootElement.EnumerateObject().First().Name);
            Assert.Equal(
                $"https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/{schema}.schema.v1.json",
                file.RootElement.GetProperty("$schema").GetString()
            );
            Assert.Equal("keep", file.RootElement.GetProperty("nested").GetProperty("$schema").GetString());
        }
        Assert.Equal("{}", run.Text("App/ui/a/layouts/nested/p.json"));
        Assert.Equal("{}", run.Text("App/ui/a/RuleConfiguration.json"));
    }

    [Theory]
    [InlineData(AppPaths.Metadata, "checkout.missingMetadata")]
    [InlineData(Text, "checkout.missingTexts")]
    [InlineData(AppPaths.LayoutSets, "layouts.schemasRequireSets")]
    public async Task MissingInputFails(string path, string code)
    {
        var run = await UpgradeRun.Of(App().WithoutFile(path), new FrontendSchemas());
        Assert.Equal(code, Assert.Single(run.Findings).Code);
    }

    [Fact]
    public async Task WarnsForMissingSettingsAndLayouts()
    {
        var run = await UpgradeRun.Of(App().WithFile("App/ui/extra/asset.txt", ""), new FrontendSchemas());
        Assert.Contains(run.Findings, f => f.Code == "layouts.missingSettings");
        Assert.Contains(run.Findings, f => f.Code == "layouts.missingPages");
    }

    [Fact]
    public async Task UnreadablePageBlocksAllSchemaWrites()
    {
        var run = await UpgradeRun.Of(App().WithFile("App/ui/a/layouts/p.json", "["), new FrontendSchemas());
        Assert.Equal(StepStatus.Blocked, run.Step("frontend.schemas").Status);
        Assert.Equal("{}", run.Text(AppPaths.Metadata));
    }
}
