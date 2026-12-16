using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class TextDataSourcesTests
{
    [Fact]
    public async Task WarnsOncePerFileIncludingNonstandardFileNames()
    {
        const string text =
            """{"resources":[{"variables":[{"dataSource":"dataModel.default"},{"dataSource":"dataModel.default"}]}]}""";
        var app = TestApp
            .Empty()
            .WithFile("App/config/texts/custom.json", text)
            .WithFile("App/config/texts/resource.nb.json", text)
            .WithFile(
                "App/config/texts/ok.json",
                """{"resources":[{"variables":[{"dataSource":"dataModel.actual"}]}]}"""
            );
        var run = await UpgradeRun.Of(app, new TextDataSources());
        Assert.Equal(2, run.Findings.Count());
        Assert.All(run.Findings, f => Assert.Equal("texts.defaultModel", f.Code));
        Assert.Empty(Assert.Single(run.Steps).ChangedFiles);
    }

    [Fact]
    public async Task MissingResourcesWarns()
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile("App/config/texts/x.json", "{}"), new TextDataSources());
        Assert.Equal("texts.missingResources", Assert.Single(run.Findings).Code);
    }

    [Fact]
    public async Task MissingFolderFails()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new TextDataSources());
        Assert.Equal("checkout.missingTexts", Assert.Single(run.Findings).Code);
    }
}
