using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ObsoleteSettingsTests
{
    private const string Id = "app.settings";
    private const string Settings = "App/appsettings.json";
    private const string Development = "App/appsettings.Development.json";

    [Fact]
    public async Task RemovesTheSettingsFromEveryFileAndLeavesTheRestAsWritten()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  // Settings of the app.
                  "AppSettings": {
                    "OpenIdWellKnownEndpoint": "http://localhost",
                    "EnforceDataTypeTaskId": true
                  },
                  "GeneralSettings": {
                    "HostName": "local.altinn.cloud",
                    "SoftValidationPrefix": "*WARNING*"
                  },
                  "FeatureManagement": { "JsonObjectInDataResponse": true, "Other": false }
                }
                """
            )
            .WithFile(Development, """{"generalsettings":{"hostname":"localhost"}}""")
            .WithFile("App/config/appsettings.json", """{"GeneralSettings":{"HostName":"elsewhere"}}""");

        var run = await UpgradeRun.Of(app, new ObsoleteSettings());

        Assert.Equal(
            """
            {
              // Settings of the app.
              "AppSettings": {
                "OpenIdWellKnownEndpoint": "http://localhost"
              },
              "GeneralSettings": {
                "SoftValidationPrefix": "*WARNING*"
              },
              "FeatureManagement": { "Other": false }
            }
            """,
            run.Text(Settings)
        );
        Assert.Equal("""{"generalsettings":{}}""", run.Text(Development));
        Assert.Equal("""{"GeneralSettings":{"HostName":"elsewhere"}}""", run.Text("App/config/appsettings.json"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([Development, Settings], step.ChangedFiles.Select(path => path.Value));
        Assert.All(
            step.Findings,
            finding => Assert.Equal(("settings.removed", FindingKind.Changed), (finding.Code, finding.Kind))
        );
        Assert.Equal(4, step.Findings.Count);
    }

    [Theory]
    [InlineData("AppSettings", "EnforceDataTypeTaskId", "false")]
    [InlineData("AppSettings", "EnforceDataTypeTaskId", "\"no\"")]
    [InlineData("FeatureManagement", "JsonObjectInDataResponse", "false")]
    [InlineData("FeatureManagement", "JsonObjectInDataResponse", "\"FALSE\"")]
    public async Task ASwitchThatWasNotOnIsRemovedAndTheFindingSaysWhatToLookAt(
        string section,
        string name,
        string value
    )
    {
        var app = TestApp
            .Empty()
            .WithFile(Settings, "{\"" + section + "\":{\"" + name + "\":" + value + ",\"Kept\":1}}");

        var run = await UpgradeRun.Of(app, new ObsoleteSettings());

        Assert.Equal("{\"" + section + "\":{\"Kept\":1}}", run.Text(Settings));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("settings.review", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Contains($"{section}:{name}", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"AppSettings":{"EnforceDataTypeTaskIdentity":true}}""")]
    [InlineData("""{"AppSettings":{"EnforceDataTypeTaskId":{"Nested":true}}}""")]
    [InlineData("""{}""")]
    public async Task HasNothingToSayAboutFilesWithoutTheSettings(string settings)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, settings), new ObsoleteSettings());

        Assert.Equal(settings, run.Text(Settings));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty((await UpgradeRun.Of(TestApp.Empty(), new ObsoleteSettings())).Step(Id).Findings);
    }

    [Fact]
    public async Task AFileThatGivesAKeyTwoValuesIsLeftToAPerson()
    {
        const string twice = """{"GeneralSettings":{"HostName":"a"},"generalsettings":{"hostname":"b"}}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, twice), new ObsoleteSettings());

        Assert.Equal(twice, run.Text(Settings));
        Assert.Equal("file.unreadablePart", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
    }
}
