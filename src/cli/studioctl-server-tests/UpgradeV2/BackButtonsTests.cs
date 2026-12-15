using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class BackButtonsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task NavigationButtonsThatShowTheBackButtonNoLongerSaySo()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "data": {
                    "layout": [
                      { "id": "shown", "type": "NavigationButtons", "showBackButton": true, "textResourceBindings": { "next": "next" } },
                      { "id": "hidden", "type": "NavigationButtons", "showBackButton": false },
                      { "id": "unsaid", "type": "NavigationButtons" },
                      { "id": "other", "type": "Button", "showBackButton": true }
                    ]
                  }
                }
                """
            );

        var run = await UpgradeRun.Of(app, new BackButtons());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  { "id": "shown", "type": "NavigationButtons", "textResourceBindings": { "next": "next" } },
                  { "id": "hidden", "type": "NavigationButtons", "showBackButton": false },
                  { "id": "unsaid", "type": "NavigationButtons" },
                  { "id": "other", "type": "Button", "showBackButton": true }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        var step = run.Step("layouts.backButtons");
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("layouts.showBackButton", finding.Code);
        Assert.Equal(new Evidence(AppPath.Parse(Page), 4, "shown"), finding.Evidence[0]);
    }

    [Fact]
    public async Task NavigationButtonsThatCannotBeReadAreLeft()
    {
        const string page =
            """{"data":{"layout":[{"id":"a","type":"NavigationButtons","showBackButton":true,"showBackButton":true}]}}""";
        var app = TestApp.Empty().WithFile(Page, page);

        var run = await UpgradeRun.Of(app, new BackButtons());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.backButtons").Findings);
    }
}
