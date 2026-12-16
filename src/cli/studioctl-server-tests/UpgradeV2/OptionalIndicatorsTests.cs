using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class OptionalIndicatorsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";
    private const string Id = "layouts.optionalIndicators";

    private static Task<UpgradeRun> Upgrade(params string[] components) =>
        UpgradeRun.Of(
            TestApp
                .Empty()
                .WithFile(Page, """{"data":{"layout":[""" + string.Join(",", components) + "]}}")
                .WithFile("App/ui/form/Settings.json", """{"labelSettings":{"optionalIndicator":true}}"""),
            new OptionalIndicators()
        );

    [Fact]
    public async Task AnIndicatorThatSaysToShowTheMarkerIsRemovedAndLabelSettingsWithNothingElse()
    {
        var run = await Upgrade(
            """{"id":"only","type":"Input","labelSettings":{"optionalIndicator":true}}""",
            """{"id":"other","type":"Dropdown","labelSettings":{"optionalIndicator":true,"someFutureSetting":1}}"""
        );

        Assert.Equal(
            """{"data":{"layout":[{"id":"only","type":"Input"},{"id":"other","type":"Dropdown","labelSettings":{"someFutureSetting":1}}]}}""",
            run.Text(Page)
        );
        Assert.Equal("""{"labelSettings":{"optionalIndicator":true}}""", run.Text("App/ui/form/Settings.json"));
        var findings = run.Step(Id).Findings;
        Assert.Equal(
            [
                (FindingKind.Changed, "layouts.markersRemoved"),
                (FindingKind.Changed, "layouts.markersRemoved"),
                (FindingKind.Info, "layouts.markerDefaults"),
            ],
            findings.Select(finding => (finding.Kind, finding.Code))
        );
        Assert.Equal(new Evidence(AppPath.Parse(Page), 1, "only"), findings[0].Evidence[0]);
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input","labelSettings":{"optionalIndicator":false}}""")]
    [InlineData("""{"id":"a","type":"Input"}""")]
    [InlineData("""{"id":"a","type":"Paragraph","labelSettings":{"optionalIndicator":true}}""")]
    [InlineData("""{"id":"a","type":"Input","labelSettings":{"optionalIndicator":true,"optionalIndicator":true}}""")]
    public async Task AnIndicatorThatHidesTheMarkerOneOnAComponentWithoutALabelAndOneThatCannotBeReadAreLeft(
        string component
    )
    {
        var run = await Upgrade(component);

        Assert.Equal("""{"data":{"layout":[""" + component + "]}}", run.Text(Page));
        Assert.Equal("layouts.markerDefaults", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task CommentsArePreservedWhenRemovingTheOptionalIndicator()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  // Page one
                  "data": { "layout": [{ "id": "a", "type": "Input", "labelSettings": { "optionalIndicator": true } }] }
                }
                """
            );

        var run = await UpgradeRun.Of(app, new OptionalIndicators());

        Assert.Equal(
            """
            {
              // Page one
              "data": { "layout": [{ "id": "a", "type": "Input" }] }
            }
            """,
            run.Text(Page)
        );
    }

    [Fact]
    public async Task AMalformedLayoutPageBlocksTheMigrationAndLeavesValidPagesUntouched()
    {
        const string broken =
            """{ "data": { "layout": [{ "id": "a", "type": "Input", "labelSettings": { "optionalIndicator": true } }""";
        const string valid =
            """{ "data": { "layout": [{ "id": "b", "type": "Input", "labelSettings": { "optionalIndicator": true } }] } }""";
        var app = TestApp.Empty().WithFile("App/ui/form/layouts/Broken.json", broken).WithFile(Page, valid);

        var run = await UpgradeRun.Of(app, new OptionalIndicators());

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(broken, run.Text("App/ui/form/layouts/Broken.json"));
        Assert.Equal(valid, run.Text(Page));
    }
}
