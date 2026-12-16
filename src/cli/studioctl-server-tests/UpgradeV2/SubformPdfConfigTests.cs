using System.Text;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class SubformPdfConfigTests
{
    private const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\"";

    /// <summary>The copy Altinn Studio generates in a subform PDF task's folder.</summary>
    private const string GeneratedCopy =
        """{ "id": "Subform", "type": "Subform", "layoutSet": "SubformFolder", "hidden": true }""";

    /// <summary>A waiting page in a subform PDF task's folder, next to the copy.</summary>
    private const string WaitingPage = """
        { "size": "L", "id": "service-task-waiting-title", "type": "Heading", "textResourceBindings": { "title": "service_task.waiting_title" } },
        { "id": "service-task-waiting-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task.waiting_body" } }
        """;

    private static string Process(params string[] tasks) =>
        $"<bpmn:definitions {Namespaces}>\n  <bpmn:process id=\"p\">\n"
        + string.Join("\n", tasks)
        + "\n  </bpmn:process>\n</bpmn:definitions>\n";

    private static string Task(string id, string type, string element = "task") =>
        $"""
                <bpmn:{element} id="{id}" name="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>{type}</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:{element}>
            """;

    private static string SubformPdfTask(
        string id,
        string? componentId = null,
        string? dataTypeId = null,
        string? uiFolder = null,
        string? filenameTextResourceKey = null
    )
    {
        var settings = new List<string>();
        if (filenameTextResourceKey is not null)
            settings.Add($"<altinn:filenameTextResourceKey>{filenameTextResourceKey}</altinn:filenameTextResourceKey>");
        if (componentId is not null)
            settings.Add($"<altinn:subformComponentId>{componentId}</altinn:subformComponentId>");
        if (dataTypeId is not null)
            settings.Add($"<altinn:subformDataTypeId>{dataTypeId}</altinn:subformDataTypeId>");
        if (uiFolder is not null)
            settings.Add($"<altinn:subformUiFolder>{uiFolder}</altinn:subformUiFolder>");

        return $"""
                <bpmn:serviceTask id="{id}" name="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>subformPdf</altinn:taskType>
                      <altinn:subformPdfConfig>
            {string.Join("\n", settings.Select(s => "            " + s))}
                      </altinn:subformPdfConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
            """;
    }

    private static TestApp WithSubformFolder(TestApp app, string folder, string dataType) =>
        app.WithFile($"App/ui/{folder}/Settings.json", $$"""{ "type": "subform", "defaultDataType": "{{dataType}}" }""")
            .WithFile($"App/ui/{folder}/layouts/Page.json", """{ "data": { "layout": [] } }""");

    private static TestApp WithTaskFolder(TestApp app, string taskId, string components) =>
        app.WithFile(
                $"App/ui/{taskId}/Settings.json",
                """{ "pages": { "order": ["ServiceTask"] }, "defaultDataType": "Model" }"""
            )
            .WithFile($"App/ui/{taskId}/layouts/ServiceTask.json", $$"""{ "data": { "layout": [{{components}}] } }""");

    private static List<string?> ComponentIds(UpgradeRun run, string taskId) =>
        [
            .. (
                JsonNode.Parse(run.Text($"App/ui/{taskId}/layouts/ServiceTask.json"))?["data"]?["layout"] as JsonArray
                ?? []
            ).Select(component => component?["id"]?.GetValue<string>()),
        ];

    private static byte[] Bytes(UpgradeRun run, string path) =>
        (run.Result.Find(AppPath.Parse(path)) ?? throw new InvalidOperationException(path)).Content.Bytes.ToArray();

    private static Task<UpgradeRun> Migrate(TestApp app) => UpgradeRun.Of(app, new SubformPdfConfig());

    [Fact]
    public async Task NamesTheSubformFolderAndRemovesTheCopy()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                Process(Task("Task_1", "data"), SubformPdfTask("SubformPdf", "Subform", "SubformModel"))
            );
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        // A folder named after the component, which the copy does not point at.
        app = WithSubformFolder(app, "Subform", "SubformModel");
        app = WithTaskFolder(app, "SubformPdf", WaitingPage + ",\n" + GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(["pdf.updatedSubformTask", "pdf.subformMetadataKey"], step.Findings.Select(f => f.Code));
        Assert.Equal(FindingKind.Changed, step.Findings[0].Kind);
        Assert.Equal(FindingKind.Warning, step.Findings[1].Kind);
        Assert.Contains("UI folder 'SubformFolder'", step.Findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("Subform component 'Subform'", step.Findings[0].Message, StringComparison.Ordinal);
        Assert.Contains(
            "Removed the Subform component from ui/SubformPdf",
            step.Findings[0].Message,
            StringComparison.Ordinal
        );
        Assert.Equal("SubformPdf", Assert.Single(step.Findings[1].Evidence).Symbol);
        Assert.Contains("metadata key subformUiFolder", step.Findings[1].Message, StringComparison.Ordinal);
        Assert.Equal(
            Process(Task("Task_1", "data"), SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")),
            run.Text(AppPaths.Process)
        );
        Assert.Equal(["service-task-waiting-title", "service-task-waiting-body"], ComponentIds(run, "SubformPdf"));
        Assert.NotNull(run.Result.Find(AppPath.Parse("App/ui/SubformFolder/Settings.json")));
    }

    [Fact]
    public async Task RemovesAFullCopyFromTheV8WaitingPage()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithTaskFolder(
            app,
            "SubformPdf",
            """
            { "size": "L", "id": "service-task-title", "type": "Heading", "textResourceBindings": { "title": "service_task_custom_pdf_default.title" } },
            { "id": "service-task-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.body" } },
            { "id": "service-task-help-text", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.help_text" } },
            { "id": "service-task-button-group", "type": "ButtonGroup", "children": ["service-task-retry-button", "service-task-back-button"] },
            { "id": "service-task-retry-button", "type": "Button", "textResourceBindings": { "title": "service_task_custom_pdf_default.retry_button" } },
            { "id": "service-task-back-button", "type": "ActionButton", "textResourceBindings": { "title": "service_task_custom_pdf_default.back_button" }, "action": "reject", "buttonStyle": "secondary" },
            { "id": "Subform", "type": "Subform", "layoutSet": "SubformFolder", "textResourceBindings": { "title": "Side1.Subform.title" }, "tableColumns": [], "hidden": true }
            """
        );

        var run = await Migrate(app);

        Assert.Equal(StepStatus.Completed, run.Step("app.subformPdfConfig").Status);
        Assert.Equal(
            [
                "service-task-title",
                "service-task-body",
                "service-task-help-text",
                "service-task-button-group",
                "service-task-retry-button",
                "service-task-back-button",
            ],
            ComponentIds(run, "SubformPdf")
        );
    }

    [Fact]
    public async Task RemovesOnlyTheCopyFromAPageWithOtherContent()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithTaskFolder(
                app,
                "SubformPdf",
                GeneratedCopy + ",\n" + """{ "id": "custom-text", "type": "Paragraph" }"""
            )
            .WithFile("App/ui/SubformPdf/RuleHandler.js", "// custom");

        var run = await Migrate(app);

        Assert.Equal(StepStatus.Completed, run.Step("app.subformPdfConfig").Status);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), run.Text(AppPaths.Process));
        Assert.Equal(["custom-text"], ComponentIds(run, "SubformPdf"));
        Assert.NotNull(run.Result.Find(AppPath.Parse("App/ui/SubformPdf/RuleHandler.js")));
    }

    [Fact]
    public async Task DoesNotRewriteTheProcessFromACopyOnAnUnreadablePage()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        var app = TestApp.Empty().WithFile(AppPaths.Process, process);
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy + """, {"other":{"id":1,"id":2}}""");

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("pdf.unreadableSubformPages", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal("App/ui/SubformPdf/layouts/ServiceTask.json", finding.Evidence[1].Path.Value);
        Assert.Contains("SubformPdf", finding.Message, StringComparison.Ordinal);
        Assert.Equal(process, run.Text(AppPaths.Process));
    }

    [Fact]
    public async Task LeavesTheTaskUnchangedWhenTheCopyIsMissing()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        var app = TestApp.Empty().WithFile(AppPaths.Process, process);
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithTaskFolder(app, "SubformPdf", WaitingPage);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(process, run.Text(AppPaths.Process));
        Assert.NotNull(run.Result.Find(AppPath.Parse("App/ui/SubformPdf/Settings.json")));
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("pdf.unresolvedSubformComponent", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("'SubformPdf'", finding.Message, StringComparison.Ordinal);
        Assert.Contains("no Subform component with id 'Subform'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesTheTaskUnchangedWhenTheCopyIsAmbiguous()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        var app = TestApp.Empty().WithFile(AppPaths.Process, process);
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithSubformFolder(app, "OtherFolder", "SubformModel");
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy)
            .WithFile(
                "App/ui/SubformPdf/layouts/Other.json",
                """{ "data": { "layout": [{ "id": "Subform", "type": "Subform", "layoutSet": "OtherFolder" }] } }"""
            );

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(process, run.Text(AppPaths.Process));
        var finding = Assert.Single(step.Findings);
        Assert.Equal("pdf.unresolvedSubformComponent", finding.Code);
        Assert.Contains("has 2 Subform component", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesTheTaskUnchangedWhenTheCopyNamesAFolderOutsideUi()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        var app = TestApp.Empty().WithFile(AppPaths.Process, process);
        app = WithTaskFolder(app, "SubformPdf", """{ "id": "Subform", "type": "Subform", "layoutSet": ".." }""");

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(process, run.Text(AppPaths.Process));
        var finding = Assert.Single(step.Findings);
        Assert.Equal("pdf.invalidSubformFolder", finding.Code);
        Assert.Contains("which is not a UI folder", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<altinn:subformDataTypeId>Model</altinn:subformDataTypeId>")]
    [InlineData(
        "<altinn:subformComponentId>Subform</altinn:subformComponentId><altinn:subformUiFolder>SubformFolder</altinn:subformUiFolder>"
    )]
    [InlineData(
        "<altinn:subformComponentId>Subform</altinn:subformComponentId><altinn:subformComponentId>Other</altinn:subformComponentId>"
    )]
    [InlineData(
        "<altinn:subformComponentId>Subform</altinn:subformComponentId><altinn:subformDataTypeId>A</altinn:subformDataTypeId><altinn:subformDataTypeId>B</altinn:subformDataTypeId>"
    )]
    [InlineData("<altinn:subformComponentId>  </altinn:subformComponentId>")]
    public async Task LeavesTheTaskUnchangedWhenItsConfigIsInvalid(string innerConfig)
    {
        var process = Process(
            $"""
                <bpmn:serviceTask id="SubformPdf" name="SubformPdf">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>subformPdf</altinn:taskType>
                      <altinn:subformPdfConfig>{innerConfig}</altinn:subformPdfConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
            """
        );
        var app = TestApp.Empty().WithFile(AppPaths.Process, process);
        app = WithSubformFolder(app, "SubformFolder", "Model");
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(process, run.Text(AppPaths.Process));
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("pdf.invalidSubformConfig", FindingKind.Manual), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task MigratesTwoSubformPdfTasks()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                Process(
                    SubformPdfTask("SubformPdf_A", "Subform", "SubformModel", filenameTextResourceKey: "pdf.name"),
                    SubformPdfTask("SubformPdf_B", "Vehicles", "VehicleModel")
                )
            );
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithSubformFolder(app, "VehicleFolder", "VehicleModel");
        app = WithTaskFolder(app, "SubformPdf_A", GeneratedCopy);
        app = WithTaskFolder(
            app,
            "SubformPdf_B",
            """{ "id": "Vehicles", "type": "Subform", "layoutSet": "VehicleFolder", "hidden": true }"""
        );

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            Process(
                SubformPdfTask("SubformPdf_A", uiFolder: "SubformFolder", filenameTextResourceKey: "pdf.name"),
                SubformPdfTask("SubformPdf_B", uiFolder: "VehicleFolder")
            ),
            run.Text(AppPaths.Process)
        );
        Assert.Empty(ComponentIds(run, "SubformPdf_A"));
        Assert.Empty(ComponentIds(run, "SubformPdf_B"));
        var metadataWarning = Assert.Single(step.Findings, f => f.Code == "pdf.subformMetadataKey");
        Assert.Contains("[SubformPdf_A, SubformPdf_B]", metadataWarning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DoesNothingWithoutASubformPdfTask()
    {
        var process = Process(Task("Task_1", "data"), Task("Task_Pdf", "pdf", "serviceTask"));
        var app = WithTaskFolder(TestApp.Empty().WithFile(AppPaths.Process, process), "Task_Pdf", WaitingPage);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.Equal(process, run.Text(AppPaths.Process));
        Assert.NotNull(run.Result.Find(AppPath.Parse("App/ui/Task_Pdf/Settings.json")));
    }

    [Fact]
    public async Task WaitsForTheLayoutSetConversion()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, process)
            .WithFile(AppPaths.LayoutSets, """{ "sets": [] }""");

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("pdf.pendingSubformLayouts", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("layout-sets.json", finding.Message, StringComparison.Ordinal);
        Assert.Equal(process, run.Text(AppPaths.Process));
    }

    [Fact]
    public async Task ReportsASubformFolderWithAnotherDataType()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        app = WithSubformFolder(app, "SubformFolder", "OtherModel");
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), run.Text(AppPaths.Process));
        var manual = Assert.Single(step.Findings, f => f.Kind == FindingKind.Manual);
        Assert.Equal("pdf.reviewSubformDataType", manual.Code);
        Assert.Contains("defaultDataType 'OtherModel'", manual.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GivesASubformFolderWithoutADataTypeTheTasksDataType()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")))
            .WithFile(
                "App/ui/SubformFolder/Settings.json",
                """{ "type": "subform", "pages": { "order": ["Page"] } }"""
            );
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), run.Text(AppPaths.Process));
        Assert.Equal(
            "SubformModel",
            JsonNode.Parse(run.Text("App/ui/SubformFolder/Settings.json"))?["defaultDataType"]?.GetValue<string>()
        );
        Assert.Contains(
            step.Findings,
            f =>
                f.Code == "pdf.updatedSubformTask"
                && f.Message.Contains(
                    "\"defaultDataType\": \"SubformModel\" to ui/SubformFolder/Settings.json",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task ReportsASubformFolderWithoutADataTypeWhenTheTaskHasNone()
    {
        const string settings = """{ "type": "subform", "pages": { "order": ["Page"] } }""";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform")))
            .WithFile("App/ui/SubformFolder/Settings.json", settings);
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), run.Text(AppPaths.Process));
        Assert.Equal(settings, run.Text("App/ui/SubformFolder/Settings.json"));
        var manual = Assert.Single(step.Findings, f => f.Kind == FindingKind.Manual);
        Assert.Equal("pdf.reviewSubformDataType", manual.Code);
        Assert.Contains(
            "had no subformDataTypeId, and ui/SubformFolder/Settings.json has no defaultDataType",
            manual.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ReportsTwoTasksThatGiveOneSubformFolderDifferentDataTypes()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                Process(
                    SubformPdfTask("SubformPdf_A", "Subform", "ModelA"),
                    SubformPdfTask("SubformPdf_B", "Subform", "ModelB")
                )
            )
            .WithFile(
                "App/ui/SubformFolder/Settings.json",
                """{ "type": "subform", "pages": { "order": ["Page"] } }"""
            );
        app = WithTaskFolder(app, "SubformPdf_A", GeneratedCopy);
        app = WithTaskFolder(app, "SubformPdf_B", GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(
            "ModelA",
            JsonNode.Parse(run.Text("App/ui/SubformFolder/Settings.json"))?["defaultDataType"]?.GetValue<string>()
        );
        var manual = Assert.Single(step.Findings, f => f.Kind == FindingKind.Manual);
        Assert.Equal("pdf.reviewSubformDataType", manual.Code);
        Assert.Contains("'SubformPdf_B' had subformDataTypeId 'ModelB'", manual.Message, StringComparison.Ordinal);
        Assert.Contains("defaultDataType 'ModelA'", manual.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MarksTheSubformFolderAsASubform()
    {
        const string settings = """
            {
              "pages": {
                "order": [
                  "Page"
                ]
              },
              "defaultDataType": "SubformModel"
            }

            """;
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = app.WithFile(
            "App/ui/SubformFolder/Settings.json",
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(settings.Replace("\n", "\r\n"))]
        );
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Completed, step.Status);
        var expected = settings.Replace("\n}", ",\n  \"type\": \"subform\"\n}", StringComparison.Ordinal);
        Assert.Equal(
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(expected.Replace("\n", "\r\n"))],
            Bytes(run, "App/ui/SubformFolder/Settings.json")
        );
        Assert.Contains(
            step.Findings,
            f =>
                f.Code == "pdf.updatedSubformTask"
                && f.Message.Contains(
                    "\"type\": \"subform\" to ui/SubformFolder/Settings.json",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task PreservesMixedCaseSettingsWithoutInsertingASecondBinding()
    {
        const string settings = """{ "Type": "subform", "DefaultDataType": "SubformModel" }""";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")))
            .WithFile("App/ui/SubformFolder/Settings.json", settings);
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);

        Assert.Equal(StepStatus.Completed, run.Step("app.subformPdfConfig").Status);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), run.Text(AppPaths.Process));
        Assert.Equal(settings, run.Text("App/ui/SubformFolder/Settings.json"));
    }

    [Theory]
    [InlineData("""{ "DefaultDataType": "first", "defaultDataType": "second" }""")]
    [InlineData("""{ "type": "subform", "Type": "receipt" }""")]
    public async Task AmbiguousSettingsKeepTheOriginalProcessAndComponent(string settings)
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, process)
            .WithFile("App/ui/SubformFolder/Settings.json", settings);
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);
        var step = run.Step("app.subformPdfConfig");

        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("pdf.unreadableSubformSettings", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("ambiguous", finding.Message, StringComparison.Ordinal);
        Assert.Equal(process, run.Text(AppPaths.Process));
        Assert.Equal(["Subform"], ComponentIds(run, "SubformPdf"));
        Assert.Equal(settings, run.Text("App/ui/SubformFolder/Settings.json"));
    }

    [Fact]
    public async Task LeavesTheTypeOfAMarkedSubformFolder()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        const string expectedSettings = """{ "type": "subform", "defaultDataType": "SubformModel" }""";
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);

        Assert.Equal(expectedSettings, run.Text("App/ui/SubformFolder/Settings.json"));
    }

    [Fact]
    public async Task KeepsCrlfAndByteOrderMark()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")).Replace("\n", "\r\n");
        var app = TestApp.Empty().WithFile(AppPaths.Process, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(process)]);
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);

        var expected = Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")).Replace("\n", "\r\n");
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(expected)], Bytes(run, AppPaths.Process));
    }

    [Fact]
    public async Task KeepsCarriageReturnLineEndings()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")).Replace("\n", "\r");
        var app = TestApp.Empty().WithFile(AppPaths.Process, process);
        app = WithSubformFolder(app, "SubformFolder", "SubformModel");
        app = WithTaskFolder(app, "SubformPdf", GeneratedCopy);

        var run = await Migrate(app);

        Assert.Equal(StepStatus.Completed, run.Step("app.subformPdfConfig").Status);
        Assert.Equal(
            Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")).Replace("\n", "\r"),
            run.Text(AppPaths.Process)
        );
    }

    [Fact]
    public async Task RunsAfterTaskFoldersInUpgradeOrder()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                Process(Task("Task_1", "data"), SubformPdfTask("SubformPdf", "Subform", "SubformModel"))
            )
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"Model"},{"id":"SubformModel"}]}""")
            .WithFile(
                AppPaths.LayoutSets,
                """
                {
                  "sets": [
                    { "id": "form", "dataType": "Model", "tasks": ["Task_1"] },
                    { "id": "subform", "dataType": "SubformModel", "type": "subform" },
                    { "id": "subform-pdf", "dataType": "Model", "tasks": ["SubformPdf"] }
                  ]
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile(
                "App/ui/form/layouts/Page1.json",
                """{ "data": { "layout": [{ "id": "Subform", "type": "Subform", "layoutSet": "subform" }] } }"""
            )
            .WithFile("App/ui/subform/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile("App/ui/subform/layouts/Page1.json", """{ "data": { "layout": [] } }""")
            .WithFile("App/ui/subform-pdf/Settings.json", """{ "pages": { "order": ["ServiceTask"] } }""")
            .WithFile(
                "App/ui/subform-pdf/layouts/ServiceTask.json",
                $$"""{ "data": { "layout": [{{WaitingPage}}, { "id": "Subform", "type": "Subform", "layoutSet": "subform", "hidden": true }] } }"""
            );

        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Project.Value, null),
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new ComponentFormProperties(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new TaskFolders(),
            new SubformPdfConfig()
        );

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.Equal(StepStatus.Completed, run.Step("app.subformPdfConfig").Status);
        Assert.Contains("<altinn:subformUiFolder>subform</altinn:subformUiFolder>", run.Text(AppPaths.Process));
        Assert.DoesNotContain("subformComponentId", run.Text(AppPaths.Process));
        Assert.Equal(["service-task-waiting-title", "service-task-waiting-body"], ComponentIds(run, "SubformPdf"));
        Assert.Null(run.Result.Find(AppPath.Parse(AppPaths.LayoutSets)));
    }
}
