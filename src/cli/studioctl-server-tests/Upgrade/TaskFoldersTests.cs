using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class TaskFoldersTests
{
    private const string Page = """{"data":{"layout":[{"id":"name","type":"Input"}]}}""";
    private const string Metadata = """{"dataTypes":[{"id":"model"},{"id":"item"}]}""";

    private static string Process(params (string Id, string Type)[] tasks) =>
        "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n  <bpmn:process id=\"p\">\n"
        + string.Concat(
            tasks.Select(task =>
                $"    <bpmn:task id=\"{task.Id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{task.Type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:task>\n"
            )
        )
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    // An app with a data task and a confirmation task, and the layout sets given.
    private static TestApp App(string layoutSets) =>
        TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, layoutSets)
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process(("Task_1", "data"), ("Task_2", "data"), ("Task_3", "confirmation")));

    // The move, with the migrations it waits for.
    private static Task<UpgradeRun> Upgrade(TestApp app) =>
        UpgradeRun.Of(V8App.WithoutProject(app), V8App.ThroughTaskFolders([new ComponentFormProperties()]));

    private static IEnumerable<string> Found(UpgradeRun run) =>
        run.Step("layouts.tasks").Findings.Select(finding => finding.Code);

    private const string RuleFile = "App/ui/form/RuleConfiguration.json";

    // A v8 app with PDF on, whose one show/hide rule the upgrade cannot convert, or without that rule.
    private static TestApp WithPdfAndARule(bool ruleLeft) =>
        TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile(RuleFile, Rules(ruleLeft))
            .WithFile("App/ui/form/RuleHandler.js", "var conditionalRuleHandlerObject = { today: () => new Date() };")
            .WithFile(
                AppPaths.Metadata,
                """{"$schema":"https://altinncdn.no/schemas/json/application/application-metadata.schema.v1.json","dataTypes":[{"id":"model"}],"enablePdfCreation":true}"""
            )
            .WithFile(AppPaths.Process, Process(("Task_1", "data")));

    private static string Rules(bool ruleLeft) =>
        ruleLeft
            ? """{"data":{"conditionalRendering":{"legacy-rule":{"selectedFunction":"today","inputParams":{"value":"model.value"},"selectedAction":"Hide","selectedFields":{"target":"name"}}}}}"""
            : """{"data":{"conditionalRendering":{}}}""";

    [Fact]
    public async Task AWaitingMoveHoldsBackOnlyTheMigrationsThatWorkInTaskFolders()
    {
        var run = await UpgradeRun.Of(
            V8App.Upgradable(WithPdfAndARule(ruleLeft: true)),
            [.. new V8ToV9Upgrade().Migrations()]
        );

        Assert.Equal(StepStatus.Manual, run.Step("layouts.conditionalRendering").Status);
        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
        var pdf = run.Step("app.pdfServiceTasks");
        Assert.Equal(StepStatus.Blocked, pdf.Status);
        Assert.Equal(["layouts.conditionalRendering"], pdf.BlockedBy);
        Assert.Contains("\"enablePdfCreation\":true", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
        Assert.Equal(StepStatus.Completed, run.Step("app.schemaRefs").Status);
        Assert.Equal(StepStatus.Completed, run.Step("app.allowedContributors").Status);
        Assert.Contains(
            "https://altinn.studio/designer/app-dist/9.0.0/schemas/json/application/application-metadata.schema.v1.json",
            run.Text(AppPaths.Metadata),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task UpgradingAgainAfterTheWorkAWaitingMoveNeedsGivesWhatOneUpgradeOfTheFinishedAppGives()
    {
        var upgrade = new V8ToV9Upgrade();
        var first = await UpgradeRun.Of(V8App.Upgradable(WithPdfAndARule(ruleLeft: true)), [.. upgrade.Migrations()]);
        var worked = first.Result.With(
            AppPath.Parse(RuleFile),
            new AppFileContent(TextContent.From(Rules(ruleLeft: false)))
        );

        var again = await UpgradeRun.Of(worked, [.. upgrade.Migrations()]);
        var once = await UpgradeRun.Of(V8App.Upgradable(WithPdfAndARule(ruleLeft: false)), [.. upgrade.Migrations()]);

        Assert.Equal(StepStatus.Completed, again.Step("app.pdfServiceTasks").Status);
        Assert.Equal(once.Result.Paths.ToArray(), again.Result.Paths.ToArray());
        foreach (var path in once.Result.Paths)
            Assert.Equal(once.Text(path.Value), again.Text(path.Value));
    }

    [Fact]
    public async Task ATaskFolderWithADeclaredDefaultDataTypeNeedsNoMappingOnTheNextUpgrade()
    {
        const string settings = """{"pages":{"order":["Page"]},"defaultDataType":"model"}""";
        var app = App("""{"sets":[{"id":"Task_1","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/Task_1/layouts/Page.json", Page)
            .WithFile("App/ui/Task_1/Settings.json", settings);
        var snapshot = V8App.Upgradable(app);
        var upgrade = new V8ToV9Upgrade();

        var first = await UpgradeRun.Of(snapshot, [.. upgrade.Migrations()]);

        Assert.Equal(["layouts.movedFolders"], Found(first));
        Assert.False(first.Has(AppPaths.LayoutSets));
        Assert.Equal(settings, first.Text("App/ui/Task_1/Settings.json"));

        var second = await UpgradeRun.Of(first.Result, [.. upgrade.Migrations()]);

        Assert.Equal(StepStatus.Completed, second.Step("layouts.tasks").Status);
        Assert.Empty(Found(second));
        Assert.Equal(first.Result.Paths.ToArray(), second.Result.Paths.ToArray());
        foreach (var path in first.Result.Paths)
            Assert.Equal(first.Result.Find(path)?.Content.Hash, second.Result.Find(path)?.Content.Hash);
    }

    [Fact]
    public async Task AConfirmationFolderWithAnUndeclaredDefaultDataTypeKeepsTheMapping()
    {
        const string mapping = """{"sets":[{"id":"Task_3","tasks":["Task_3"]}]}""";
        const string settings = """{"pages":{"order":["Page"]},"defaultDataType":"retired"}""";
        var app = App(mapping)
            .WithFile("App/ui/Task_3/layouts/Page.json", Page)
            .WithFile("App/ui/Task_3/Settings.json", settings);

        var run = await Upgrade(app);

        Assert.Equal(["layouts.undeclaredDataType"], Found(run));
        Assert.Contains("retired", Assert.Single(run.Step("layouts.tasks").Findings).Message, StringComparison.Ordinal);
        Assert.Equal(mapping, run.Text(AppPaths.LayoutSets));
        Assert.Equal(settings, run.Text("App/ui/Task_3/Settings.json"));
    }

    [Fact]
    public async Task ALayoutSetMovesToTheFolderOfItsTaskWithTheDataTypeItFillsIn()
    {
        byte[] image = [0, 255, 10];
        var app = App(
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}],"uiSettings":{"hideCloseButton":true}}"""
            )
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/Settings.json", "{\n  // the order\n  \"pages\": { \"order\": [\"Page\"] }\n}\n")
            .WithFile("App/ui/form/assets/image.png", image)
            .WithFile("App/ui/other/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.False(run.Has(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/form/layouts/Page.json"));
        Assert.False(run.Has("App/ui/form/Settings.json"));
        Assert.Equal(Page, run.Text("App/ui/Task_1/layouts/Page.json"));
        Assert.Equal(image, run.Bytes("App/ui/Task_1/assets/image.png"));
        Assert.Equal(
            "{\n  // the order\n  \"pages\": { \"order\": [\"Page\"] },\n  \"defaultDataType\": \"model\"\n}\n",
            run.Text("App/ui/Task_1/Settings.json")
        );
        Assert.Equal("{\"hideCloseButton\":true}\n", run.Text(AppPaths.UiSettings));
        Assert.Equal(Page, run.Text("App/ui/other/layouts/Page.json"));
        Assert.Equal(
            ["layouts.taskSettings", "layouts.movedFolders", "layouts.movedFolders", "layouts.movedFolders"],
            Found(run)
        );
    }

    [Fact]
    public async Task ALayoutSetOfMoreTasksIsCopiedToTheFolderOfEach()
    {
        var app = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1","Task_2","Task_1"]}]}""")
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/RuleHandler.js", "// rules");

        var run = await Upgrade(app);

        foreach (var task in new[] { "Task_1", "Task_2" })
        {
            Assert.Equal(Page, run.Text($"App/ui/{task}/layouts/Page.json"));
            Assert.Equal("// rules", run.Text($"App/ui/{task}/RuleHandler.js"));
            Assert.Contains(
                "\"defaultDataType\": \"model\"",
                run.Text($"App/ui/{task}/Settings.json"),
                StringComparison.Ordinal
            );
        }
        Assert.False(run.Has("App/ui/form/layouts/Page.json"));
        Assert.False(run.Has(AppPaths.UiSettings));
    }

    [Theory]
    [InlineData("""{"id":"items","dataType":"item","type":"subform","tasks":["Task_1"]}""", false, "item", "subform")]
    [InlineData("""{"id":"items","dataType":"item","tasks":["Task_1"]}""", true, "item", null)]
    [InlineData("""{"id":"items","dataType":"item"}""", false, "item", null)]
    [InlineData("""{"id":"items","type":"receipt"}""", false, null, "receipt")]
    public async Task ASubformAndALayoutSetWithoutTasksKeepTheirFolder(
        string set,
        bool listed,
        string? dataType,
        string? type
    )
    {
        var app = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},""" + set + "]}")
            .WithFile(
                "App/ui/form/layouts/Page.json",
                listed ? """{"data":{"layout":[{"id":"list","type":"Subform","layoutSet":"items"}]}}""" : Page
            )
            .WithFile("App/ui/items/layouts/Item.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.Equal(Page, run.Text("App/ui/items/layouts/Item.json"));
        Assert.False(run.Has("App/ui/Task_2/layouts/Item.json"));
        Assert.True(
            FormsUiSettingsDocument.TryParse(
                TextContent.From(run.Text("App/ui/items/Settings.json")),
                out var file,
                out _
            )
        );
        Assert.True(new V9UiSettingsParser(file).TryParse(out var settings, out _));
        Assert.Equal((dataType, type), (settings.DefaultDataType, settings.Type));
    }

    [Fact]
    public async Task ATaskThatNeedsNoDataTypeGetsNone()
    {
        var app = App("""{"sets":[{"id":"confirm","tasks":["Task_3"]}]}""")
            .WithFile("App/ui/confirm/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(Page, run.Text("App/ui/Task_3/layouts/Page.json"));
        Assert.False(run.Has("App/ui/Task_3/Settings.json"));
    }

    [Theory]
    [InlineData("""{"sets":[{"id":"form","tasks":["Task_1"]}]}""", "layouts.missingDataType")]
    [InlineData("""{"sets":[{"id":"form","dataType":"other","tasks":["Task_1"]}]}""", "layouts.undeclaredDataType")]
    [InlineData("""{"sets":[{"id":"form","tasks":["Task_9"]}]}""", "layouts.missingDataType")]
    [InlineData(
        """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"Form"}]}""",
        "layouts.duplicateLayoutSet"
    )]
    [InlineData(
        """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"gone","dataType":"model"}]}""",
        "layouts.missingFolder"
    )]
    [InlineData("""{"sets":[{"id":"form","dataType":"model","tasks":["other"]}]}""", "layouts.destinationCollision")]
    [InlineData("""{"sets":[{"id":"form","dataType":"model","tasks":["a/b"]}]}""", "layouts.invalidMapping")]
    [InlineData("""{"sets":[{"id":"form","dataType":"model","tasks":["CON"]}]}""", "layouts.invalidMapping")]
    [InlineData("""{"sets":[{"id":"form","dataType":7}]}""", "file.unreadablePart")]
    [InlineData(
        """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}],"uiSettings":{"hideCloseButton":false}}""",
        "layouts.globalSettingsConflict"
    )]
    [InlineData("""{"sets":[{"id":"form","dataType":"item","tasks":["Task_1"]}]}""", "layouts.settingsConflict")]
    [InlineData(
        """{"sets":[{"id":"form","dataType":"model","type":"subform","tasks":["Task_1"]}]}""",
        "layouts.subformTask"
    )]
    public async Task NothingMovesWhileALayoutSetCannotBeMoved(string layoutSets, string code)
    {
        var app = App(layoutSets)
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/Settings.json", """{"defaultDataType":"model"}""")
            .WithFile("App/ui/other/layouts/Page.json", Page)
            .WithFile(AppPaths.UiSettings, """{"hideCloseButton":true}""");

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Contains(code, Found(run));
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
        Assert.Equal(Page, run.Text("App/ui/form/layouts/Page.json"));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Fact]
    public async Task AnUnknownTaskTypeWithoutDataTypeIsLeftToAPerson()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process(("Task_1", "approval")))
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(["layouts.unknownTaskType"], Found(run));
    }

    [Fact]
    public async Task TheMoveWaitsWhileWorkIsLeftInThePagesAndNotForAMinimumLeftToAPerson()
    {
        const string rules =
            """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"absent","selectedFields":{"a":"name"}}}}}""";
        var app = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/RuleConfiguration.json", rules)
            .WithFile("App/ui/form/RuleHandler.js", "var conditionalRuleHandlerObject = {};");

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.conditionalRendering").Status);
        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
        Assert.True(run.Has(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));

        var minimum = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(
                "App/ui/form/layouts/Page.json",
                """{"data":{"layout":[{"id":"files","type":"FileUpload","required":true,"minNumberOfAttachments":0}]}}"""
            );

        var moved = await Upgrade(minimum);

        Assert.Equal(StepStatus.Manual, moved.Step("layouts.formProperties").Status);
        Assert.Equal(StepStatus.Completed, moved.Step("layouts.tasks").Status);
        Assert.True(moved.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Fact]
    public async Task AnAppWithoutLayoutSetsIsLeftWithoutAWord()
    {
        var app = TestApp.Empty().WithFile("App/ui/layouts/Page.json", Page).WithFile("App/ui/Settings.json", "{}");

        var run = await Upgrade(app);

        Assert.Empty(run.Step("layouts.tasks").Findings);
        Assert.Equal(Page, run.Text("App/ui/layouts/Page.json"));
    }

    [Fact]
    public async Task ATaskThatOnlyV7SaysIsADataTaskNeedsADataType()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(
                AppPaths.Process,
                "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:old=\"http://altinn.no\">"
                    + "<bpmn:process id=\"p\"><bpmn:task id=\"Task_1\" old:tasktype=\"data\" /></bpmn:process></bpmn:definitions>"
            )
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(["layouts.missingDataType"], Found(run));
    }

    [Fact]
    public async Task AMoveThatWaitsHoldsBackNoMigrationOfTheDataTypesOrTheProcess()
    {
        var app = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile(
                "App/ui/form/RuleConfiguration.json",
                """{"data":{"conditionalRendering":{"hide":{"selectedFunction":"absent","selectedFields":{"a":"name"}}}}}"""
            );

        var run = await UpgradeRun.Of(
            V8App.WithoutProject(app),
            [.. V8App.ThroughTaskFolders([]), new DataTypeTaskIds()]
        );

        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
        Assert.Equal(StepStatus.Completed, run.Step("app.dataTypeTaskIds").Status);
    }

    [Fact]
    public async Task UnfinishedDataProcessingRulesHoldBackTheMove()
    {
        var rules = """
            {
              "data": {
                "ruleConnection": {
                  "r1": {
                    "selectedFunction": "unsupported",
                    "inputParams": { "a": "FieldA" },
                    "outParams": { "outParam0": "FieldB" }
                  }
                }
              }
            }
            """;
        var app = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/RuleConfiguration.json", rules)
            .WithFile("App/ui/form/RuleHandler.js", "var ruleHandlerObject = {};")
            .WithFile(
                "App/models/Model.cs",
                "namespace App.Models; public class Model { public int? FieldA { get; set; } public int? FieldB { get; set; } }"
            )
            .WithFile(
                AppPaths.Metadata,
                """{"id":"org/app","dataTypes":[{"id":"model","appLogic":{"classRef":"App.Models.Model"}}]}"""
            );

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.calculations").Status);
        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
        Assert.True(run.Has(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Fact]
    public async Task AFileAtADestinationTaskPathStopsTheMove()
    {
        const string layoutSets = """
            { "sets": [
              { "id": "first", "dataType": "model", "tasks": ["Task_1"] },
              { "id": "second", "dataType": "model", "tasks": ["Task_2"] }
            ] }
            """;
        var app = App(layoutSets)
            .WithFile("App/ui/first/layouts/Page.json", Page)
            .WithFile("App/ui/second/layouts/Page.json", Page)
            .WithFile("App/ui/Task_2", "Keep this file");

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Equal(["layouts.destinationCollision"], Found(run));
        Assert.Contains("Task_2", run.Step("layouts.tasks").Findings[0].Message, StringComparison.Ordinal);
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
        Assert.Equal("Keep this file", run.Text("App/ui/Task_2"));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Theory]
    [InlineData("App/ui/settings.json", "layouts.settingsPathCollision")]
    [InlineData("App/ui/Settings.json/child", "layouts.settingsPathCollision")]
    [InlineData("App/ui/form/settings.json", "layouts.settingsPathCollision")]
    [InlineData("App/ui/form/Settings.json/child", "layouts.settingsPathCollision")]
    [InlineData("App/ui/Task_2/SETTINGS.JSON", "layouts.destinationCollision")]
    [InlineData("App/ui/Task_1/Settings.json/child", "layouts.destinationCollision")]
    public async Task ExistingNamesCannotAliasTheSettingsFiles(string collidingPath, string code)
    {
        const string layoutSets =
            """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1","Task_2"]}],"uiSettings":{"hideCloseButton":true}}""";
        var app = App(layoutSets).WithFile("App/ui/form/layouts/Page.json", Page).WithFile(collidingPath, "{}");

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Contains(code, Found(run));
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
        Assert.False(run.Has(AppPaths.UiSettings));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("payment")]
    [InlineData("signing")]
    public async Task BindingPreservesBomCrlfAndLeadingCommentsForTaskTypesRequiringADataType(string taskType)
    {
        const string before =
            "// { leading comment\r\n{\r\n  \"pages\" : { \"order\" : [\"A B\"] }, // comment\r\n}\r\n";
        byte[] sourceBytes = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(before)];
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process(("Task_1", taskType)))
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/Settings.json", sourceBytes);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.False(run.Has(AppPaths.LayoutSets));
        const string expected =
            "// { leading comment\r\n{\r\n  \"pages\" : { \"order\" : [\"A B\"] },\r\n  \"defaultDataType\" : \"model\", // comment\r\n}\r\n";
        byte[] expectedBytes = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(expected)];
        Assert.Equal(expectedBytes, run.Bytes("App/ui/Task_1/Settings.json"));
    }

    [Theory]
    [InlineData("""{ "defaultDataType":"model", "extra" : "A B" }""")]
    [InlineData("""{"DefaultDataType":"model","extra":"A B"}""")]
    [InlineData("""{"default\u0044ataType":"mo\u0064el"}""")]
    public async Task ExistingMatchingSettingsAreCopiedWithoutRewriting(string settings)
    {
        var app = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/Settings.json", settings);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.Equal(settings, run.Text("App/ui/Task_1/Settings.json"));
        Assert.DoesNotContain("layouts.taskSettings", Found(run));
    }

    [Theory]
    [InlineData("""{"defaultDataType":"Model"}""")]
    [InlineData("""{"TYPE":"receipt"}""")]
    [InlineData("""{"defaultDataType":"model","defaultDataType":"other"}""")]
    [InlineData("""{"defaultDataType":1}""")]
    [InlineData("""{"DEFAULTDATATYPE":"  "}""")]
    public async Task ConflictingOrUnreadableSourceSettingsStopTheMove(string settings)
    {
        const string layoutSets = """{"sets":[{"id":"form","dataType":"model","type":"subform"}]}""";
        var app = App(layoutSets)
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/Settings.json", settings);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Equal(["layouts.settingsConflict"], Found(run));
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
    }

    [Fact]
    public async Task MalformedSourceSettingsBlockTheMove()
    {
        const string layoutSets = """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""";
        var app = App(layoutSets)
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/Settings.json", """{"pages":""");

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Fact]
    public async Task EquivalentGlobalSettingsAreLeftByteForByte()
    {
        byte[] existing = "\uFEFF// keep\r\n{ \"hideCloseButton\" : true, }\r\n"u8.ToArray();
        var app = App(
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}],"uiSettings":{"hideCloseButton":true}}"""
            )
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile(AppPaths.UiSettings, existing);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.False(run.Has(AppPaths.LayoutSets));
        Assert.Equal(existing, run.Bytes(AppPaths.UiSettings));
    }

    [Fact]
    public async Task GlobalSettingsWithExtraPropertiesConflictWithUiSettings()
    {
        const string layoutSets =
            """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}],"uiSettings":{"hideCloseButton":true}}""";
        var app = App(layoutSets)
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile(AppPaths.UiSettings, """{"hideCloseButton":true,"preserve":1}""");

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Equal(["layouts.globalSettingsConflict"], Found(run));
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    public async Task UnreadableGlobalSettingsBlockTheMove(string globalSettings)
    {
        const string layoutSets =
            """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}],"uiSettings":{"hideCloseButton":true}}""";
        var app = App(layoutSets)
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile(AppPaths.UiSettings, globalSettings);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".git")]
    [InlineData(".vs")]
    [InlineData("CON.txt")]
    [InlineData("com1")]
    [InlineData("a\\b")]
    [InlineData("c:other")]
    [InlineData("layout-sets.json")]
    [InlineData("Settings.json")]
    [InlineData("name.")]
    [InlineData("name ")]
    [InlineData("name\0")]
    public async Task EverySetAndTaskIdMustBeAValidFolderName(string invalid)
    {
        var encoded = System.Text.Json.JsonSerializer.Serialize(invalid);
        foreach (
            var mapping in new[]
            {
                $$"""{"sets":[{"id":{{encoded}}}]}""",
                $$"""{"sets":[{"id":"form","dataType":"model","tasks":[{{encoded}}]}]}""",
            }
        )
        {
            var app = App(mapping).WithFile("App/ui/form/layouts/Page.json", Page);

            var run = await Upgrade(app);

            Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
            Assert.Equal(["layouts.invalidMapping"], Found(run));
            Assert.Equal(mapping, run.Text(AppPaths.LayoutSets));
        }
    }

    [Theory]
    [InlineData("""{"sets":[{"id":null}]}""", "file.unreadablePart")]
    [InlineData("""{"sets":[{"id":""}]}""", "file.unreadablePart")]
    [InlineData("""{"sets":[{"id":"form","dataType":"model","tasks":[null]}]}""", "file.unreadablePart")]
    [InlineData("""{"sets":[{"id":"form","dataType":"model","tasks":[""]}]}""", "layouts.invalidMapping")]
    public async Task NullOrEmptySetAndTaskIdsStopTheMove(string mapping, string code)
    {
        var app = App(mapping).WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Contains(code, Found(run));
        Assert.Equal(mapping, run.Text(AppPaths.LayoutSets));
    }

    [Theory]
    [InlineData("bin")]
    [InlineData("obj")]
    public async Task TaskFoldersNamedBinOrObjAreAllowed(string taskId)
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, $$"""{"sets":[{"id":"form","dataType":"model","tasks":["{{taskId}}"]}]}""")
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process((taskId, "data")))
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.False(run.Has(AppPaths.LayoutSets));
        Assert.True(run.Has($"App/ui/{taskId}/Settings.json"));
    }

    [Theory]
    [InlineData(
        """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1","task_1"]}]}""",
        "layouts.duplicateDestination"
    )]
    [InlineData(
        """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"second","dataType":"item","tasks":["Task_1"]}]}""",
        "layouts.duplicateDestination"
    )]
    [InlineData(
        """{"sets":[{"id":"form","dataType":"model","tasks":["second"]},{"id":"second","dataType":"item","tasks":["Task_2"]}]}""",
        "layouts.sourceOverwrite"
    )]
    [InlineData("""{"sets":[{"id":"form","dataType":"Model","tasks":["Task_1"]}]}""", "layouts.undeclaredDataType")]
    [InlineData("""{"sets":[{"id":"form","type":"subform"}]}""", "layouts.missingDataType")]
    public async Task DuplicateCaseDestinationsSourceOverwritesAndCaseSensitiveDataTypesStopTheMove(
        string mapping,
        string code
    )
    {
        var app = App(mapping)
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/second/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Contains(code, Found(run));
        Assert.Equal(mapping, run.Text(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Theory]
    [InlineData("feedback", "task")]
    [InlineData("pdf", "serviceTask")]
    [InlineData("subformPdf", "serviceTask")]
    public async Task TaskTypesWithOptionalDataTypeMoveWithoutCreatingSettings(string taskType, string element)
    {
        var process =
            "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n  <bpmn:process id=\"p\">\n"
            + $"    <bpmn:{element} id=\"Task_1\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{taskType}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>\n"
            + "  </bpmn:process>\n</bpmn:definitions>\n";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, process)
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.False(run.Has(AppPaths.LayoutSets));
        Assert.Equal(Page, run.Text("App/ui/Task_1/layouts/Page.json"));
        Assert.False(run.Has("App/ui/Task_1/Settings.json"));
    }

    // v9 shows a folder with settings and pages as a form, whatever the type of its task
    [Theory]
    [InlineData("feedback", "task")]
    [InlineData("confirmation", "task")]
    [InlineData("pdf", "serviceTask")]
    public async Task ATaskShownAsAFormNeedsADataTypeWhateverItsType(string taskType, string element)
    {
        var process =
            "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n  <bpmn:process id=\"p\">\n"
            + $"    <bpmn:{element} id=\"Task_1\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{taskType}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>\n"
            + "  </bpmn:process>\n</bpmn:definitions>\n";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, process)
            .WithFile("App/ui/form/Settings.json", """{"pages":{"order":["Page"]}}""")
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Equal(["layouts.missingDataType"], Found(run));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Fact]
    public async Task ACustomReceiptMovesWithoutADataType()
    {
        // v9 shows the built-in receipt instead of a custom receipt without a data type
        var app = App(
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"receipt","tasks":["CustomReceipt"]}]}"""
            )
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/receipt/Settings.json", """{"pages":{"order":["Page"]}}""")
            .WithFile("App/ui/receipt/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.Equal(Page, run.Text("App/ui/CustomReceipt/layouts/Page.json"));
    }

    [Theory]
    [InlineData("FEEDBACK")]
    [InlineData(" pdf ")]
    [InlineData("custom")]
    public async Task UnknownTaskTypeSpellingsWithoutDataTypeAreLeftToAPerson(string taskType)
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process(("Task_1", taskType)))
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Equal(["layouts.unknownTaskType"], Found(run));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }

    [Fact]
    public async Task MissingMetadataReportsMetadataUnavailableAndMalformedMetadataBlocks()
    {
        const string layoutSets = """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""";
        var withoutMetadata = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, layoutSets)
            .WithFile(AppPaths.Process, Process(("Task_1", "signing")))
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var missingRun = await Upgrade(withoutMetadata);

        Assert.Equal(StepStatus.Manual, missingRun.Step("layouts.tasks").Status);
        Assert.Equal(["layouts.metadataUnavailable"], Found(missingRun));
        Assert.Equal(layoutSets, missingRun.Text(AppPaths.LayoutSets));

        var malformedRun = await Upgrade(withoutMetadata.WithFile(AppPaths.Metadata, "{"));

        Assert.Equal(StepStatus.Blocked, malformedRun.Step("layouts.tasks").Status);
        Assert.Equal(layoutSets, malformedRun.Text(AppPaths.LayoutSets));
    }

    [Theory]
    [InlineData("""{"id":"other","dataType":"missing"}""", "layouts.undeclaredDataType")]
    [InlineData("""{"id":"other","tasks":["Task_2"]}""", "layouts.unknownTaskType")]
    public async Task AnUnresolvedSetHoldsBackEveryOtherSetToo(string otherSet, string code)
    {
        var mapping = $$"""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{{otherSet}}]}""";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, mapping)
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process(("Task_1", "data"), ("Task_2", "custom")))
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/other/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Manual, run.Step("layouts.tasks").Status);
        Assert.Equal([code], Found(run));
        Assert.Equal(mapping, run.Text(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
        Assert.False(run.Has("App/ui/Task_2/layouts/Page.json"));
    }

    [Theory]
    [InlineData("model", true)]
    [InlineData("extra", true)]
    [InlineData("missing", false)]
    public async Task DuplicateDataTypeIdsInMetadataStillAllowValidReferences(string dataType, bool moves)
    {
        const string duplicateMetadata = """{"dataTypes":[{"id":"extra"},{"id":"model"},{"ID":"extra"}]}""";
        var mapping = $$$"""{"sets":[{"id":"form","dataType":"{{{dataType}}}","tasks":["Task_1","Task_2"]}]}""";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, mapping)
            .WithFile(AppPaths.Metadata, duplicateMetadata)
            .WithFile(AppPaths.Process, Process(("Task_1", "data"), ("Task_2", "data")))
            .WithFile("App/ui/form/layouts/Page.json", Page);

        var run = await Upgrade(app);

        Assert.Equal(moves ? StepStatus.Completed : StepStatus.Manual, run.Step("layouts.tasks").Status);
        if (!moves)
        {
            Assert.All(Found(run), code => Assert.Equal("layouts.undeclaredDataType", code));
            Assert.Equal(mapping, run.Text(AppPaths.LayoutSets));
            return;
        }

        Assert.False(run.Has(AppPaths.LayoutSets));
        foreach (var task in new[] { "Task_1", "Task_2" })
        {
            Assert.Equal(Page, run.Text($"App/ui/{task}/layouts/Page.json"));
            Assert.Contains(
                $"\"defaultDataType\": \"{dataType}\"",
                run.Text($"App/ui/{task}/Settings.json"),
                StringComparison.Ordinal
            );
        }
    }

    [Fact]
    public async Task SubformReferencedInAPageWithCommentsAndTrailingCommasKeepsItsFolderAndReportsTasksWithoutTypeHint()
    {
        const string commentedPage = """
            {
              // Entries are filled in on the subform's own pages.
              "data": { "layout": [{ "id": "sub", "type": "Subform", "layoutSet": "items", },], },
            }
            """;
        var sharedTask = App(
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"items","dataType":"item","tasks":["Task_1"]}]}"""
            )
            .WithFile("App/ui/form/layouts/Page.json", commentedPage)
            .WithFile("App/ui/items/layouts/Item.json", Page);

        var moved = await Upgrade(sharedTask);

        Assert.Equal(StepStatus.Completed, moved.Step("layouts.tasks").Status);
        Assert.True(moved.Has("App/ui/Task_1/layouts/Page.json"));
        Assert.True(moved.Has("App/ui/items/layouts/Item.json"));

        var ownTask = App(
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]},{"id":"items","dataType":"item","tasks":["Task_2"]}]}"""
            )
            .WithFile("App/ui/form/layouts/Page.json", commentedPage)
            .WithFile("App/ui/items/layouts/Item.json", Page);

        var held = await Upgrade(ownTask);

        Assert.Equal(StepStatus.Manual, held.Step("layouts.tasks").Status);
        var finding = Assert.Single(held.Step("layouts.tasks").Findings);
        Assert.Equal("layouts.subformTask", finding.Code);
        Assert.Contains("Task_2", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("remove type", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Task_1")]
    [InlineData("Task_1", "Task_2")]
    [InlineData("form", "Task_2")]
    public async Task UnresolvedMinimumRequirementsFollowEachTaskPageAfterTheMove(params string[] tasks)
    {
        var destinations = System.Text.Json.JsonSerializer.Serialize(tasks);
        const string pageWithMinimum =
            """{"data":{"layout":[{"id":"item","type":"RepeatingGroup","required":true,"minCount":0}]}}""";
        var app = App($$"""{"sets":[{"id":"form","dataType":"model","tasks":{{destinations}}}]}""")
            .WithFile("App/ui/form/layouts/Page.json", pageWithMinimum)
            .WithFile("App/ui/form/resources/icon.svg", "<svg />");

        var first = await Upgrade(app);
        var second = await UpgradeRun.Of(
            first.Result.Given(V8Code.Analysis, null),
            V8App.ThroughTaskFolders([new ComponentFormProperties()])
        );

        Assert.Equal(StepStatus.Completed, first.Step("layouts.tasks").Status);
        Assert.Empty(second.Step("layouts.tasks").Findings);
        foreach (var task in tasks)
            Assert.True(first.Has($"App/ui/{task}/layouts/Page.json"));
        if (!tasks.Contains("form", StringComparer.Ordinal))
            Assert.False(first.Has("App/ui/form/layouts/Page.json"));

        var expectedPaths = tasks.Select(task => AppPath.Parse($"App/ui/{task}/layouts/Page.json")).Order().ToArray();
        var repeated = second
            .Step("layouts.formProperties")
            .Findings.Where(finding => finding.Code == "layouts.minimum")
            .OrderBy(finding => finding.Evidence[0].Path)
            .ToArray();
        Assert.Equal(expectedPaths, repeated.Select(finding => finding.Evidence[0].Path));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"data": [] }""")]
    [InlineData("""{"data": { "layout": {} } }""")]
    [InlineData("""{"data": """)]
    public async Task NonLayoutJsonInALayoutsFolderBlocksTheMove(string notALayout)
    {
        const string layoutSets = """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""";
        var app = App(layoutSets)
            .WithFile("App/ui/form/layouts/Page.json", Page)
            .WithFile("App/ui/form/layouts/Notes.json", notALayout);

        var run = await Upgrade(app);

        Assert.Equal(StepStatus.Blocked, run.Step("layouts.tasks").Status);
        Assert.Equal(layoutSets, run.Text(AppPaths.LayoutSets));
        Assert.False(run.Has("App/ui/Task_1/layouts/Page.json"));
    }
}
