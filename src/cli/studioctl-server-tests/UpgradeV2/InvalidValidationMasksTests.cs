using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class InvalidValidationMasksTests
{
    private const string TaskSettings = "App/ui/Task_1/Settings.json";
    private const string GlobalSettings = "App/ui/Settings.json";

    [Fact]
    public async Task AddsInvalidToTaskAndGlobalValidationOnNavigationLists()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                TaskSettings,
                """
                {
                  "pages": {
                    "order": ["Page1"],
                    "validationOnNavigation": { "page": "current", "show": ["Schema", "Required"] }
                  }
                }
                """
            )
            .WithFile(GlobalSettings, """{"validationOnNavigation":{"show":["Schema"]}}""");

        var run = await UpgradeRun.Of(app, new InvalidValidationMasks());

        Assert.Equal(
            """
            {
              "pages": {
                "order": ["Page1"],
                "validationOnNavigation": { "page": "current", "show": ["Schema", "Invalid", "Required"] }
              }
            }
            """,
            run.Text(TaskSettings)
        );
        Assert.Equal("""{"validationOnNavigation":{"show":["Schema", "Invalid"]}}""", run.Text(GlobalSettings));

        var step = run.Step("app.invalidValidationMasks");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(2, step.Findings.Count);
        Assert.All(step.Findings, finding => Assert.Equal("validation.addedInvalid", finding.Code));
        Assert.Equal(
            new Evidence(AppPath.Parse(TaskSettings), 4, "validationOnNavigation"),
            step.Findings[0].Evidence[0]
        );
        Assert.Equal(
            new Evidence(AppPath.Parse(GlobalSettings), 1, "validationOnNavigation"),
            step.Findings[1].Evidence[0]
        );
    }

    [Fact]
    public async Task MigratesSingleFolderAppSettingsUnderPages()
    {
        var app = TestApp
            .Empty()
            .WithFile(GlobalSettings, """{"pages":{"validationOnNavigation":{"show":["Schema"]}}}""");

        var run = await UpgradeRun.Of(app, new InvalidValidationMasks());

        Assert.Equal(
            """{"pages":{"validationOnNavigation":{"show":["Schema", "Invalid"]}}}""",
            run.Text(GlobalSettings)
        );
        Assert.Single(run.Step("app.invalidValidationMasks").Findings);
    }

    [Fact]
    public async Task LeavesAlreadyMigratedOtherListsAndOtherFilesUntouched()
    {
        const string taskAlready = """{"pages":{"validationOnNavigation":{"show":["Schema","Invalid"]}}}""";
        const string taskAll = """{"pages":{"validationOnNavigation":{"show":["All"]}}}""";
        const string taskEmpty = """{"pages":{"validationOnNavigation":{"show":[]}}}""";
        const string taskComponent = """{"pages":{"validationOnNavigation":{"show":["Component"]}}}""";
        const string taskUnrelated =
            """{"pages":{"ValidationOnNavigation":{"show":["Schema"]},"options":["Schema"],"show":["Schema"]}}""";
        const string otherFile = """{"validationOnNavigation":{"show":["Schema"]}}""";

        var app = TestApp
            .Empty()
            .WithFile("App/ui/Task_1/Settings.json", taskAlready)
            .WithFile("App/ui/Task_2/Settings.json", taskAll)
            .WithFile("App/ui/Task_3/Settings.json", taskEmpty)
            .WithFile("App/ui/Task_4/Settings.json", taskComponent)
            .WithFile("App/ui/Task_5/Settings.json", taskUnrelated)
            .WithFile("App/ui/options.json", otherFile);

        var run = await UpgradeRun.Of(app, new InvalidValidationMasks());

        Assert.Equal(taskAlready, run.Text("App/ui/Task_1/Settings.json"));
        Assert.Equal(taskAll, run.Text("App/ui/Task_2/Settings.json"));
        Assert.Equal(taskEmpty, run.Text("App/ui/Task_3/Settings.json"));
        Assert.Equal(taskComponent, run.Text("App/ui/Task_4/Settings.json"));
        Assert.Equal(taskUnrelated, run.Text("App/ui/Task_5/Settings.json"));
        Assert.Equal(otherFile, run.Text("App/ui/options.json"));
        Assert.Empty(run.Step("app.invalidValidationMasks").Findings);
    }

    [Fact]
    public async Task PreservesBomCommentsUnicodeAndLineEndings()
    {
        const string content =
            "{\r\n\t// Validation\r\n\t\"title\": \"Bøker\",\r\n\t\"pages\": {\r\n\t\t\"validationOnNavigation\": { \"show\": [\"Schema\",] },\r\n\t},\r\n}\r\n";
        var app = TestApp
            .Empty()
            .WithFile(TaskSettings, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(content)]);

        var run = await UpgradeRun.Of(app, new InvalidValidationMasks());

        const string expected =
            "{\r\n\t// Validation\r\n\t\"title\": \"Bøker\",\r\n\t\"pages\": {\r\n\t\t\"validationOnNavigation\": { \"show\": [\"Schema\", \"Invalid\"] },\r\n\t},\r\n}\r\n";
        var file = run.Result.Find(AppPath.Parse(TaskSettings));
        Assert.NotNull(file);
        Assert.Equal(
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(expected)],
            file.Content.Bytes.ToArray()
        );
    }

    [Fact]
    public async Task SkipsAppsWithoutUiAndUnparseableValidationLists()
    {
        var emptyRun = await UpgradeRun.Of(TestApp.Empty(), new InvalidValidationMasks());
        var emptyStep = emptyRun.Step("app.invalidValidationMasks");
        Assert.Equal(StepStatus.Completed, emptyStep.Status);
        Assert.Empty(emptyStep.Findings);

        const string malformed = """{"pages":{"validationOnNavigation":{"show":"Schema"}}}""";
        var malformedRun = await UpgradeRun.Of(
            TestApp.Empty().WithFile(TaskSettings, malformed),
            new InvalidValidationMasks()
        );
        Assert.Equal(malformed, malformedRun.Text(TaskSettings));
        Assert.Empty(malformedRun.Step("app.invalidValidationMasks").Findings);
    }

    [Fact]
    public async Task RegisteredInUpgradeAfterSubformPdfConfigAndBeforeIndexAndNavigationValidation()
    {
        var migrations = new V8ToV9Upgrade()
            .Migrations(UpgradeRun.Snapshot(TestApp.Empty()).Description)
            .Select(migration => migration.Id)
            .ToList();

        var subform = migrations.IndexOf("app.subformPdfConfig");
        var masks = migrations.IndexOf("app.invalidValidationMasks");
        var index = migrations.IndexOf("app.indexCshtml");
        var nav = migrations.IndexOf("app.navigationValidation");

        Assert.True(subform >= 0 && masks > subform);
        Assert.True(index > masks);
        Assert.True(nav > masks);

        // Runs after TaskFolders moves uiSettings into App/ui/Settings.json.
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/layout-sets.json",
                """
                {
                  "sets": [{ "id": "form", "dataType": "model", "tasks": ["Task_1"] }],
                  "uiSettings": { "validationOnNavigation": { "show": ["Schema"] } }
                }
                """
            )
            .WithFile(
                "App/ui/form/Settings.json",
                """{"pages":{"order":["Page1"],"validationOnNavigation":{"show":["Schema"]}}}"""
            )
            .WithFile("App/ui/form/layouts/Page1.json", """{"data":{"layout":[]}}""");

        var chain = new V8ToV9Upgrade()
            .Migrations(UpgradeRun.Snapshot(app).Description)
            .Where(migration =>
                migration.Id == "project.framework"
                || migration.Id.StartsWith("layouts.", StringComparison.Ordinal)
                || migration.Id is "app.subformPdfConfig" or "app.invalidValidationMasks"
            )
            .ToArray();

        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V9Packages.Value, new PublishedPackages([])),
            chain
        );

        Assert.Contains("\"Schema\", \"Invalid\"", run.Text("App/ui/Task_1/Settings.json"), StringComparison.Ordinal);
        Assert.Contains("\"Schema\", \"Invalid\"", run.Text(GlobalSettings), StringComparison.Ordinal);
    }
}
