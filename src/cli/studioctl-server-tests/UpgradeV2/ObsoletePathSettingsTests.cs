using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ObsoletePathSettingsTests
{
    private const string Id = "app.obsoletePathSettings";
    private const string Settings = "App/appsettings.json";
    private const string Development = "App/appsettings.Development.json";

    [Fact]
    public async Task NamesEachSettingAndMarksTheOnesThatSayWhereV8DidNotLookWithoutIt()
    {
        const string settings = """
            {
              "AppSettings": {
                "AppBasePath": "",
                "OptionsFolder": "options/",
                "UiFolder": "layouts/",
                "AppOidcProvider": "altinn"
              }
            }
            """;
        const string development =
            """{ "appSettings": { "ConfigurationFolder": "config" }, "AppSettings:ProcessFileName": "flow.bpmn" }""";
        var app = TestApp.Empty().WithFile(Settings, settings).WithFile(Development, development);

        var run = await UpgradeRun.Of(app, new ObsoletePathSettings());

        Assert.Equal(settings, run.Text(Settings));
        Assert.Equal(development, run.Text(Development));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Equal(
            [
                ("settings.defaultPaths", FindingKind.Info, Development, "AppSettings:ConfigurationFolder", 1),
                ("settings.customPaths", FindingKind.Warning, Development, "AppSettings:ProcessFileName", 1),
                ("settings.defaultPaths", FindingKind.Info, Settings, "AppSettings:AppBasePath", 3),
                ("settings.defaultPaths", FindingKind.Info, Settings, "AppSettings:OptionsFolder", 4),
                ("settings.customPaths", FindingKind.Warning, Settings, "AppSettings:UiFolder", 5),
            ],
            step.Findings.Select(finding =>
            {
                var where = Assert.Single(finding.Evidence);
                return (finding.Code, finding.Kind, where.Path.Value, where.Symbol, where.Line);
            })
        );
        var custom = step.Findings.Single(finding => finding.Evidence[0].Symbol == "AppSettings:UiFolder");
        Assert.Contains("'layouts/', where v8 took 'ui/'", custom.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "AppSettings": { "AppOidcProvider": "altinn" } }""")]
    [InlineData("""{ "AppSettings": { "UiFolder": null } }""")]
    [InlineData("""{ "Other": { "UiFolder": "layouts/" } }""")]
    [InlineData("""{}""")]
    public async Task HasNothingToSayWithoutTheSettings(string settings)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, settings), new ObsoletePathSettings());

        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty((await UpgradeRun.Of(TestApp.Empty(), new ObsoletePathSettings())).Step(Id).Findings);
    }

    [Fact]
    public async Task ABasePathOtherThanTheAppsFolderIsMarked()
    {
        var app = TestApp.Empty().WithFile(Settings, """{"AppSettings":{"AppBasePath":"/app/"}}""");

        var finding = Assert.Single((await UpgradeRun.Of(app, new ObsoletePathSettings())).Step(Id).Findings);

        Assert.Equal("settings.customPaths", finding.Code);
        Assert.Contains("where v8 took the app's folder", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileThatCannotBeReadIsLeftToTheEngine()
    {
        var app = TestApp
            .Empty()
            .WithFile(Settings, """{"AppSettings":{"UiFolder":"ui/"}}""")
            .WithFile("App/appsettings.Staging.json", "not json");

        var run = await UpgradeRun.Of(app, new ObsoletePathSettings());

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
    }
}
