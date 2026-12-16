using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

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
        UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Project.Value, null),
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new ComponentFormProperties(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new TaskFolders()
        );

    private static byte[] Bytes(UpgradeRun run, string path) =>
        (run.Result.Find(AppPath.Parse(path)) ?? throw new InvalidOperationException(path)).Content.Bytes.ToArray();

    private static bool Has(UpgradeRun run, string path) => run.Result.Find(AppPath.Parse(path)) is not null;

    private static IEnumerable<string> Found(UpgradeRun run) =>
        run.Step("layouts.tasks").Findings.Select(finding => finding.Code);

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
        Assert.False(Has(run, AppPaths.LayoutSets));
        Assert.False(Has(run, "App/ui/form/layouts/Page.json"));
        Assert.False(Has(run, "App/ui/form/Settings.json"));
        Assert.Equal(Page, run.Text("App/ui/Task_1/layouts/Page.json"));
        Assert.Equal(image, Bytes(run, "App/ui/Task_1/assets/image.png"));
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
        Assert.False(Has(run, "App/ui/form/layouts/Page.json"));
        Assert.False(Has(run, AppPaths.UiSettings));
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
        Assert.False(Has(run, "App/ui/Task_2/layouts/Item.json"));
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
        Assert.False(Has(run, "App/ui/Task_3/Settings.json"));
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
        Assert.False(Has(run, "App/ui/Task_1/layouts/Page.json"));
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
        Assert.True(Has(run, AppPaths.LayoutSets));
        Assert.False(Has(run, "App/ui/Task_1/layouts/Page.json"));

        var minimum = App("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(
                "App/ui/form/layouts/Page.json",
                """{"data":{"layout":[{"id":"files","type":"FileUpload","required":true,"minNumberOfAttachments":0}]}}"""
            );

        var moved = await Upgrade(minimum);

        Assert.Equal(StepStatus.Manual, moved.Step("layouts.formProperties").Status);
        Assert.Equal(StepStatus.Completed, moved.Step("layouts.tasks").Status);
        Assert.True(Has(moved, "App/ui/Task_1/layouts/Page.json"));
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
            UpgradeRun.Snapshot(app).Given(V8Project.Value, null),
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new TaskFolders(),
            new DataTypeTaskIds()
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
        Assert.True(Has(run, AppPaths.LayoutSets));
        Assert.False(Has(run, "App/ui/Task_1/layouts/Page.json"));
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
        Assert.False(Has(run, "App/ui/Task_1/layouts/Page.json"));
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
        Assert.False(Has(run, "App/ui/Task_1/layouts/Page.json"));
        Assert.False(Has(run, AppPaths.UiSettings));
    }
}
