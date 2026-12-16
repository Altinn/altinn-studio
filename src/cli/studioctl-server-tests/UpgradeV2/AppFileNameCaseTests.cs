using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AppFileNameCaseTests
{
    [Fact]
    public async Task IsQuietForAnAppWithTheNamesV9Reads()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/config/applicationmetadata.json", "{}")
            .WithFile("App/config/assets.json", "{}")
            .WithFile("App/config/authorization/policy.xml", "<p/>")
            .WithFile("App/config/process/process.bpmn", "<p/>")
            .WithFile("App/config/texts/resource.nb.json", "{}")
            .WithFile("App/models/model.schema.json", "{}")
            .WithFile("App/models/model.cs", "")
            .WithFile("App/options/land.json", "[]")
            .WithFile("App/options/Land.json", "[]")
            .WithFile("App/ui/Settings.json", "{}")
            .WithFile("App/ui/footer.json", "{}")
            .WithFile("App/ui/Task_1/Settings.json", "{}")
            .WithFile("App/ui/Task_1/layouts/page1.json", "{}")
            .WithFile("App/wwwroot/custom-css/a.css", "")
            .WithFile("App/wwwroot/custom-js/a.js", "");

        var run = await UpgradeRun.Of(app, new AppFileNameCase());

        Assert.Equal(StepStatus.Completed, run.Step("app.appFileNameCase").Status);
        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task ReportsNamesThatDifferOnlyInCaseWithTheNameToUse()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/config/applicationmetadata.json", "{}")
            .WithFile("App/config/texts/Resource.en.json", "{}")
            .WithFile("App/models/other.Schema.json", "{}")
            .WithFile("App/options/kommuner.JSON", "[]")
            .WithFile("App/ui/settings.json", "{}")
            .WithFile("App/ui/Footer.json", "{}")
            .WithFile("App/ui/Task_2/settings.json", "{}")
            .WithFile("App/ui/Task_2/Layouts/page2.json", "{}")
            .WithFile("App/wwwroot/Custom-CSS/a.css", "");

        var run = await UpgradeRun.Of(app, new AppFileNameCase());

        Assert.Equal(StepStatus.Manual, run.Step("app.appFileNameCase").Status);
        var issue = Assert.Single(run.Findings, f => f.Kind == FindingKind.Manual);
        Assert.All(run.Findings, f => Assert.Equal("app.fileNameCase", f.Code));
        Assert.Equal(8, issue.Evidence.Count);
        Assert.Equal(
            [
                "config/texts/Resource.en.json: rename the file to resource.en.json",
                "models/other.Schema.json: rename the file to other.schema.json",
                "options/kommuner.JSON: rename the file to kommuner.json",
                "ui/Footer.json: rename the file to footer.json",
                "ui/Task_2/Layouts: rename the folder to layouts",
                "ui/Task_2/settings.json: rename the file to Settings.json",
                "ui/settings.json: rename the file to Settings.json",
                "wwwroot/Custom-CSS: rename the folder to custom-css",
            ],
            run.Findings.Where(f => f.Kind == FindingKind.Warning).Select(f => f.Message)
        );
    }

    [Fact]
    public async Task ReportsATopLevelFolderWithTheWrongCaseAndDoesNotLookInsideIt()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Config/ApplicationMetadata.json", "{}")
            .WithFile("App/Models/model.Schema.json", "{}");

        var run = await UpgradeRun.Of(app, new AppFileNameCase());

        Assert.Equal(StepStatus.Manual, run.Step("app.appFileNameCase").Status);
        Assert.Equal(
            ["Config: rename the folder to config", "Models: rename the folder to models"],
            run.Findings.Where(f => f.Kind == FindingKind.Warning).Select(f => f.Message)
        );
    }

    [Fact]
    public async Task IsQuietWhenTheAppFolderHasNoFiles()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new AppFileNameCase());

        Assert.Equal(StepStatus.Completed, run.Step("app.appFileNameCase").Status);
        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task ReportsWrongCasingOnACaseInsensitiveSnapshot()
    {
        var snapshot = AppSnapshot.Create(
            [
                KeyValuePair.Create(AppPath.Parse("App/ui/settings.json"), new AppFileContent(() => "{}"u8.ToArray())),
                KeyValuePair.Create(
                    AppPath.Parse("App/config/Assets.json"),
                    new AppFileContent(() => "{}"u8.ToArray())
                ),
            ],
            ignoreCase: true
        );

        var run = await UpgradeRun.Of(snapshot, new AppFileNameCase());

        Assert.Equal(StepStatus.Manual, run.Step("app.appFileNameCase").Status);
        Assert.Equal(
            [
                "config/Assets.json: rename the file to assets.json",
                "ui/settings.json: rename the file to Settings.json",
            ],
            run.Findings.Where(f => f.Kind == FindingKind.Warning).Select(f => f.Message)
        );
    }

    [Fact]
    public async Task DoesNotReportAWrongCasedTwinWhenTheExpectedNameAlsoExists()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/options/land.json", "[]")
            .WithFile("App/options/land.JSON", "[]")
            .WithFile("App/ui/Settings.json", "{}")
            .WithFile("App/ui/settings.json", "{}");

        var run = await UpgradeRun.Of(app, new AppFileNameCase());

        Assert.Equal(StepStatus.Completed, run.Step("app.appFileNameCase").Status);
        Assert.Empty(run.Findings);
    }
}
