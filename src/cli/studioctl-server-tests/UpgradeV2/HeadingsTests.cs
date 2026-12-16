using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class HeadingsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task AHeaderBecomesAHeadingAndAHeadingWithoutASizeGetsTheSizeItWasShownAt()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "$schema": "https://altinncdn.no/schemas/json/layout/layout.schema.v1.json",
                  "data": {
                    "layout": [
                      // the title of the page
                      {
                        "id": "title",
                        "type": "Header",
                        "textResourceBindings": { "title": "page.title" },
                        "size": "L"
                      },
                      { "id": "part", "type": "Header", "textResourceBindings": { "title": "part.title" } },
                      { "id": "done", "type": "Heading", "size": "M" },
                      { "id": "half", "type": "Heading" },
                      { "id": "name", "type": "Input", "header": { "type": "Header" } },
                    ]
                  }
                }
                """
            )
            .WithFile("App/ui/layouts/Flat.json", """{"data":{"layout":[{"id":"old","type":"Header"}]}}""");

        var run = await UpgradeRun.Of(app, new Headings());

        Assert.Equal(
            """
            {
              "$schema": "https://altinncdn.no/schemas/json/layout/layout.schema.v1.json",
              "data": {
                "layout": [
                  // the title of the page
                  {
                    "id": "title",
                    "type": "Heading",
                    "textResourceBindings": { "title": "page.title" },
                    "size": "L"
                  },
                  { "id": "part", "type": "Heading", "textResourceBindings": { "title": "part.title" }, "size": "S" },
                  { "id": "done", "type": "Heading", "size": "M" },
                  { "id": "half", "type": "Heading", "size": "S" },
                  { "id": "name", "type": "Input", "header": { "type": "Header" } },
                ]
              }
            }
            """,
            run.Text(Page)
        );
        Assert.Equal(
            """{"data":{"layout":[{"id":"old","type":"Heading","size":"S"}]}}""",
            run.Text("App/ui/layouts/Flat.json")
        );
        var step = run.Step("layouts.headings");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            [
                "layouts.headingType title",
                "layouts.headingType part",
                "layouts.headingSize part",
                "layouts.headingSize half",
                "layouts.headingType old",
                "layouts.headingSize old",
            ],
            step.Findings.Select(finding => $"{finding.Code} {finding.Evidence[0].Symbol}")
        );
        Assert.Equal(new Evidence(AppPath.Parse(Page), 6, "title"), step.Findings[0].Evidence[0]);
    }

    [Fact]
    public async Task APageWithNothingToChangeIsLeftAndAComponentThatCannotBeReadIsLeftForTheCheck()
    {
        const string page = """{"data":{"layout":[{"id":"a","type":"Heading","size":"S"},{"type":"Header"}]}}""";
        var app = TestApp.Empty().WithFile(Page, page).WithFile("App/ui/form/Settings.json", """{"type":"Header"}""");

        var run = await UpgradeRun.Of(app, new LayoutComponents(), new Headings());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.headings").Findings);
        var check = run.Step("layouts.components");
        Assert.Equal(StepStatus.Manual, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("file.unreadablePart", finding.Code);
        Assert.Contains("/data/layout/1/id", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHeadingWithNullSizeGetsTheDefaultSize()
    {
        var app = TestApp
            .Empty()
            .WithFile(Page, """{"data":{"layout":[{"id":"nulled","type":"Header","size":null}]}}""");

        var run = await UpgradeRun.Of(app, new Headings());

        Assert.Equal("""{"data":{"layout":[{"id":"nulled","type":"Heading","size":"S"}]}}""", run.Text(Page));
        Assert.Equal(
            ["layouts.headingType", "layouts.headingSize"],
            run.Step("layouts.headings").Findings.Select(finding => finding.Code)
        );
    }

    [Fact]
    public async Task Summary2OverridesNamingHeaderBecomeHeadingWithoutAddingASize()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "data": {
                    "layout": [
                      {
                        "id": "summary",
                        "type": "Summary2",
                        "overrides": [
                          { "componentType": "Header", "hidden": true },
                          { "componentType": "Heading", "hidden": false }
                        ]
                      }
                    ]
                  }
                }
                """
            );

        var run = await UpgradeRun.Of(app, new Headings());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "summary",
                    "type": "Summary2",
                    "overrides": [
                      { "componentType": "Heading", "hidden": true },
                      { "componentType": "Heading", "hidden": false }
                    ]
                  }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        var finding = Assert.Single(run.Step("layouts.headings").Findings);
        Assert.Equal("layouts.headingType", finding.Code);
        Assert.Equal("summary", finding.Evidence[0].Symbol);
    }
}
