using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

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
                    "SoftValidationPrefix": "*WARNING*"
                  },
                  "FeatureManagement": { "JsonObjectInDataResponse": true, "Other": false }
                }
                """
            )
            .WithFile(Development, """{"appsettings":{"enforcedatatypetaskid":true}}""")
            .WithFile("App/config/appsettings.json", """{"AppSettings":{"EnforceDataTypeTaskId":true}}""");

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
        Assert.Equal("""{"appsettings":{}}""", run.Text(Development));
        Assert.Equal("""{"AppSettings":{"EnforceDataTypeTaskId":true}}""", run.Text("App/config/appsettings.json"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([Development, Settings], step.ChangedFiles.Select(path => path.Value));
        Assert.All(
            step.Findings,
            finding => Assert.Equal(("settings.removed", FindingKind.Changed), (finding.Code, finding.Kind))
        );
        Assert.Equal(3, step.Findings.Count);
    }

    [Theory]
    [InlineData("AppSettings", "EnforceDataTypeTaskId", "false", "taskIds in applicationmetadata.json")]
    [InlineData("AppSettings", "EnforceDataTypeTaskId", "\"False\"", "taskIds in applicationmetadata.json")]
    [InlineData("AppSettings", "EnforceDataTypeTaskId", "\"no\"", "taskIds in applicationmetadata.json")]
    [InlineData("FeatureManagement", "JsonObjectInDataResponse", "false", "instead of a text")]
    [InlineData("FeatureManagement", "JsonObjectInDataResponse", "\"FALSE\"", "instead of a text")]
    public async Task ASwitchThatWasNotOnIsRemovedAndTheFindingSaysWhatToLookAt(
        string section,
        string name,
        string value,
        string advice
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
        Assert.Contains(advice, finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"AppSettings":{"EnforceDataTypeTaskId":{"Nested":true}}}""", "AppSettings:EnforceDataTypeTaskId")]
    [InlineData(
        """{"FeatureManagement":{"JsonObjectInDataResponse":[]}}""",
        "FeatureManagement:JsonObjectInDataResponse"
    )]
    public async Task WarnsAboutANonScalarSettingAndStillRemovesOtherSettings(string settings, string key)
    {
        var app = TestApp
            .Empty()
            .WithFile(Settings, settings)
            .WithFile(Development, """{"FeatureManagement":{"JsonObjectInDataResponse":true}}""");

        var run = await UpgradeRun.Of(app, new ObsoleteSettings());

        Assert.Equal(settings, run.Text(Settings));
        Assert.Equal("""{"FeatureManagement":{}}""", run.Text(Development));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var warning = Assert.Single(run.Step(Id).Findings, f => f.Code == "settings.remove");
        Assert.Equal(FindingKind.Warning, warning.Kind);
        Assert.Equal(key, Assert.Single(warning.Evidence).Symbol);
        Assert.StartsWith($"Remove {key} from appsettings.json:", warning.Message, StringComparison.Ordinal);
        if (key == "FeatureManagement:JsonObjectInDataResponse")
            Assert.Contains("instead of a text", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        """{"PlatformSettings":{"ApiStorageEndpoint":"http://localhost:5101/storage/api/v1/","ApiPdfEndpoint":"http://localhost:5070/api/v1/"}}""",
        """{"PlatformSettings":{"ApiStorageEndpoint":"http://localhost:5101/storage/api/v1/"}}"""
    )]
    [InlineData(
        """{"PlatformSettings":{"ApiPdfEndpoint":"https://platform.altinn.no/pdf/api/v1/"},"Kept":1}""",
        """{"Kept":1}"""
    )]
    public async Task RemovesTheAddressOfTheOldPdfServiceWhateverItSays(string settings, string expected)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, settings), new ObsoleteSettings());

        Assert.Equal(expected, run.Text(Settings));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("settings.unread", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal("PlatformSettings:ApiPdfEndpoint", Assert.Single(finding.Evidence).Symbol);

        var again = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, expected), new ObsoleteSettings());
        Assert.Equal(expected, again.Text(Settings));
        Assert.Empty(again.Step(Id).Findings);
    }

    [Theory]
    [InlineData("""{"AppSettings":{"EnforceDataTypeTaskIdentity":true}}""")]
    [InlineData(
        """{"AppSettings":{"Hostname":"altinn3local.no"},"MyIntegration":{"HostName":"example.com"},"MySettings":{"JsonObjectInDataResponse":true}}"""
    )]
    [InlineData("""{"GeneralSettings":{"HostName":"altinn3local.no"}}""")]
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

    [Fact]
    public async Task PreservesBomCrLfAndComments()
    {
        const string before = """
            {
              "AppSettings": {
                "UiFolder": "custom-path/",
                "EnforceDataTypeTaskId": true
              },
              // mælk
              "generalSettings": {
                "Other": { "HostName": "keep" }
              },
              "FeatureManagement": {
                "JsonObjectInDataResponse": "true"
              }
            }
            """;
        const string expected = """
            {
              "AppSettings": {
                "UiFolder": "custom-path/"
              },
              // mælk
              "generalSettings": {
                "Other": { "HostName": "keep" }
              },
              "FeatureManagement": {
              }
            }
            """;
        byte[] bom = System.Text.Encoding.UTF8.GetPreamble();
        var app = TestApp
            .Empty()
            .WithFile(Settings, [.. bom, .. System.Text.Encoding.UTF8.GetBytes(before.ReplaceLineEndings("\r\n"))]);

        var run = await UpgradeRun.Of(app, new ObsoleteSettings());

        var afterBytes =
            run.Result.Find(Altinn.Studio.Common.Domain.App.AppPath.Parse(Settings))?.Content.Bytes.ToArray() ?? [];
        Assert.Equal([.. bom, .. System.Text.Encoding.UTF8.GetBytes(expected.ReplaceLineEndings("\r\n"))], afterBytes);
        Assert.All(
            run.Step(Id).Findings,
            finding =>
            {
                Assert.Equal("settings.removed", finding.Code);
                Assert.DoesNotContain("taskIds in applicationmetadata.json", finding.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("instead of a text", finding.Message, StringComparison.Ordinal);
            }
        );
    }

    [Theory]
    [InlineData(
        """{"GeneralSettings:HostName":"other","GeneralSettings":{"HostName":"example"}}""",
        "file.unreadablePart"
    )]
    [InlineData("""{"AppSettings":{"EnforceDataTypeTaskId":false""", "file.unreadable")]
    [InlineData("""[{},{}]""", "file.unreadable")]
    public async Task ConflictingFlattenedOrInvalidFilesBlockTheMigrationWithoutDisclosingValues(
        string settings,
        string code
    )
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, settings), new ObsoleteSettings());

        Assert.Equal(settings, run.Text(Settings));
        var finding = Assert.Single(run.Step("app.read").Findings);
        Assert.Equal(code, finding.Code);
        Assert.DoesNotContain("example", finding.Message, StringComparison.Ordinal);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
    }

    [Fact]
    public async Task InvalidUtf8BlocksTheMigrationAndLeavesBytesUntouched()
    {
        byte[] content = [.. "{ \"GeneralSettings\": { \"HostName\": \""u8, 0xFF, .. "\" } }"u8];
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, content), new ObsoleteSettings());

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(
            content,
            run.Result.Find(Altinn.Studio.Common.Domain.App.AppPath.Parse(Settings))?.Content.Bytes.ToArray()
        );
    }
}
