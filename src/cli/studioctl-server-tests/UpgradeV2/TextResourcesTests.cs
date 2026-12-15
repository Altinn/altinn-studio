using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class TextResourcesTests
{
    [Fact]
    public async Task ATextResourceThatCannotBeReadIsLeftToAPerson()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/config/texts/resource.nb.json", """{"resources":[{"id":"a","value":"A"}]}""")
            .WithFile(
                "App/config/texts/resource.en.json",
                """{"resources":[{"id":"a"},{"value":"A"},{"id":"b","value":7}]}"""
            );

        var step = (await UpgradeRun.Of(app, new TextResources())).Step("app.textResources");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(["/resources/1/id", "/resources/2/value"], step.Findings.Select(f => f.Evidence[0].Symbol));
        Assert.All(
            step.Findings,
            finding => Assert.Contains("resource.en.json", finding.Message, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task HasNothingToSayAboutTextsThatCanBeRead()
    {
        var app = TestApp.Empty().WithFile("App/config/texts/resource.nb.json", """{"resources":[{"id":"a"}]}""");

        Assert.Empty((await UpgradeRun.Of(app, new TextResources())).Step("app.textResources").Findings);
    }
}
