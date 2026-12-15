using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class GridXlTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task AGridLosesItsWidthForTheWidestScreensAndKeepsTheOthers()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "data": {
                    "layout": [
                      { "id": "withMd", "type": "Input", "grid": { "xs": 12, "md": 6, "xl": 4 } },
                      { "id": "onlyXl", "type": "Input", "grid": { "xl": 8 }, "textResourceBindings": { "title": "Velg" } },
                      {
                        "id": "group",
                        "type": "Group",
                        "grid": {
                          "lg": 8,
                          "innerGrid": { "md": 6, "xl": 4 },
                          "labelGrid": { "lg": 4 },
                          "validationGrid": { "xs": 12, "xl": 10 }
                        }
                      },
                      { "id": "custom", "type": "Custom", "xl": "unrelated", "settings": { "grid": { "xl": 42 } } }
                    ]
                  }
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{"grid":{"xl":4}}""");

        var run = await UpgradeRun.Of(app, new GridXl());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  { "id": "withMd", "type": "Input", "grid": { "xs": 12, "md": 6 } },
                  { "id": "onlyXl", "type": "Input", "grid": { }, "textResourceBindings": { "title": "Velg" } },
                  {
                    "id": "group",
                    "type": "Group",
                    "grid": {
                      "lg": 8,
                      "innerGrid": { "md": 6 },
                      "labelGrid": { "lg": 4 },
                      "validationGrid": { "xs": 12 }
                    }
                  },
                  { "id": "custom", "type": "Custom", "xl": "unrelated", "settings": { "grid": { "xl": 42 } } }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        Assert.Equal("""{"grid":{"xl":4}}""", run.Text("App/ui/form/Settings.json"));
        var step = run.Step("layouts.gridXl");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(["withMd", "onlyXl", "group"], step.Findings.Select(finding => finding.Evidence[0].Symbol));
        Assert.All(step.Findings, finding => Assert.Equal("layouts.gridXl", finding.Code));
        Assert.Equal(new Evidence(AppPath.Parse(Page), 5, "onlyXl"), step.Findings[1].Evidence[0]);
    }

    [Fact]
    public async Task AComponentWhoseGridCannotBeReadIsLeft()
    {
        const string page =
            """{"data":{"layout":[{"id":"a","type":"Input","grid":{"xl":4,"xl":6}},{"type":"Input","grid":{"xl":4}}]}}""";
        var app = TestApp.Empty().WithFile(Page, page);

        var run = await UpgradeRun.Of(app, new GridXl());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.gridXl").Findings);
    }
}
