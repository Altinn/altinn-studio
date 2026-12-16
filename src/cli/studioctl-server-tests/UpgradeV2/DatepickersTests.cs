using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class DatepickersTests
{
    private const string Page = "App/ui/form/layouts/Dates.json";

    [Fact]
    public async Task ADatepickerKeepsStoringTheTimeAndAFormatOfMomentGetsTheSameInUnicode()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "data": {
                    "layout": [
                      // previously "format": "DD.MM.YYYY"
                      { "id": "born", "type": "Datepicker", "format": "DD.MM.YYYY" },
                      { "id": "from", "type": "Datepicker", "timeStamp": false, "format": "DD/MM/YYYY" },
                      { "id": "to", "type": "Datepicker", "timeStamp": true, "format": "YYYY-MM-DD" },
                      { "id": "month", "type": "Datepicker", "timeStamp": false, "format": "MM.yyyy" },
                      { "id": "text", "type": "Paragraph", "format": "DD.MM.YYYY" }
                    ]
                  }
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{"type":"Datepicker","format":"DD.MM.YYYY"}""");

        var run = await UpgradeRun.Of(app, new Datepickers());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  // previously "format": "DD.MM.YYYY"
                  { "id": "born", "type": "Datepicker", "format": "dd.MM.yyyy", "timeStamp": true },
                  { "id": "from", "type": "Datepicker", "timeStamp": false, "format": "dd/MM/yyyy" },
                  { "id": "to", "type": "Datepicker", "timeStamp": true, "format": "yyyy-MM-dd" },
                  { "id": "month", "type": "Datepicker", "timeStamp": false, "format": "MM.yyyy" },
                  { "id": "text", "type": "Paragraph", "format": "DD.MM.YYYY" }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        Assert.Equal("""{"type":"Datepicker","format":"DD.MM.YYYY"}""", run.Text("App/ui/form/Settings.json"));
        var step = run.Step("layouts.datepickers");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            [
                "layouts.datepickerTimeStamp born",
                "layouts.datepickerFormat born",
                "layouts.datepickerFormat from",
                "layouts.datepickerFormat to",
            ],
            step.Findings.Select(finding => $"{finding.Code} {finding.Evidence[0].Symbol}")
        );
        Assert.Equal(new Evidence(AppPath.Parse(Page), 5, "born"), step.Findings[0].Evidence[0]);
    }

    [Fact]
    public async Task ADatepickerThatCannotBeReadIsLeft()
    {
        const string page =
            """{"data":{"layout":[{"id":"a","type":"Datepicker","timeStamp":"yes","format":"DD.MM.YYYY"}]}}""";
        var app = TestApp.Empty().WithFile(Page, page);

        var run = await UpgradeRun.Of(app, new Datepickers());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.datepickers").Findings);
    }

    [Fact]
    public async Task APageWhereALegacyFormatAppearsOnlyInCommentsIsLeftUntouched()
    {
        const string page = """
            {
              "data": {
                "layout": [
                  // "format": "DD/MM/YYYY"
                  {
                    "id": "date",
                    "type": "Datepicker",
                    "timeStamp": false,
                    "format": "dd/MM/yyyy"
                  }
                ]
              }
            }
            """;
        var app = TestApp.Empty().WithFile(Page, page);

        var run = await UpgradeRun.Of(app, new Datepickers());

        Assert.Equal(page, run.Text(Page));
        Assert.Empty(run.Step("layouts.datepickers").Findings);
    }
}
