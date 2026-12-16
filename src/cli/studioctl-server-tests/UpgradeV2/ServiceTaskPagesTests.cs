using System.Text;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ServiceTaskPagesTests
{
    private const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\"";

    /// <summary>The page Altinn Studio Designer generates for a v8 PDF task, after the layout migrations.</summary>
    private static string DesignerPage() =>
        """
            { "size": "L", "id": "service-task-title", "type": "Heading", "textResourceBindings": { "title": "service_task_custom_pdf_default.title" } },
            { "id": "service-task-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.body" } },
            { "id": "service-task-help-text", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.help_text" } },
            { "id": "service-task-button-group", "type": "ButtonGroup", "children": ["service-task-retry-button", "service-task-back-button"] },
            { "id": "service-task-retry-button", "type": "Button", "textResourceBindings": { "title": "service_task_custom_pdf_default.retry_button" } },
            { "id": "service-task-back-button", "type": "ActionButton", "textResourceBindings": { "title": "service_task_custom_pdf_default.back_button" }, "action": "reject", "buttonStyle": "secondary" }
            """;

    private const string PreviewWaitingPage = """
        { "size": "L", "id": "service-task-waiting-title", "type": "Heading", "textResourceBindings": { "title": "service_task.waiting_title" } },
        { "id": "service-task-waiting-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task.waiting_body" } }
        """;

    private static string Settings(string order = "\"ServiceTask\"") =>
        $$"""
            {
              "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layoutSettings.schema.v1.json",
              "pages": {
                "pdfLayoutName": "PdfLayout",
                "order": [{{order}}]
              }
            }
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

    private static string ServiceTask(string id, string type) => Task(id, type, "serviceTask");

    private static string PdfServiceTask(string id) => ServiceTask(id, "pdf");

    private static TestApp WithTaskFolder(TestApp app, string folder, string? settings, string components)
    {
        if (settings is not null)
            app = app.WithFile($"App/ui/{folder}/Settings.json", settings);
        return app.WithFile($"App/ui/{folder}/layouts/PdfLayout.json", """{ "data": { "layout": [] } }""")
            .WithFile(
                $"App/ui/{folder}/layouts/ServiceTask.json",
                $$"""
                {
                  "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layout.schema.v1.json",
                  "data": { "layout": [{{components}}] }
                }
                """
            );
    }

    private static bool Has(UpgradeRun run, string path) => run.Result.Find(AppPath.Parse(path)) is not null;

    private static byte[] Bytes(UpgradeRun run, string path) =>
        (run.Result.Find(AppPath.Parse(path)) ?? throw new InvalidOperationException(path)).Content.Bytes.ToArray();

    private static Task<UpgradeRun> Migrate(TestApp app) => UpgradeRun.Of(app, new ServiceTaskPages());

    [Theory]
    [InlineData("PDF")]
    [InlineData(" pdf ")]
    public async Task ATaskThatOnlyResemblesABuiltInServiceTaskKeepsItsPages(string type)
    {
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(Task("Task_1", type))),
            "Task_1",
            Settings(),
            DesignerPage()
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.Equal(Settings(), run.Text("App/ui/Task_1/Settings.json"));
        Assert.True(Has(run, "App/ui/Task_1/layouts/ServiceTask.json"));
    }

    [Fact]
    public async Task RemovesThePageAltinnStudioGenerated()
    {
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(Task("Task_1", "data"), PdfServiceTask("PdfTask"))),
            "PdfTask",
            Settings(),
            DesignerPage()
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        var decision = Assert.Single(step.Findings);
        Assert.Equal(("process.removedGeneratedPage", FindingKind.Changed), (decision.Code, decision.Kind));
        Assert.Equal(
            new Evidence(AppPath.Parse("App/ui/PdfTask/Settings.json"), 0, "pages.order"),
            Assert.Single(decision.Evidence)
        );
        Assert.Equal(Settings(order: ""), run.Text("App/ui/PdfTask/Settings.json"));
        Assert.False(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
        Assert.True(Has(run, "App/ui/PdfTask/layouts/PdfLayout.json"));
        Assert.Contains(
            "Removed the page 'ServiceTask' Altinn Studio generated in ui/PdfTask",
            decision.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task MatchesRegardlessOfPropertyOrderAndKeepsTheSettingsFormatting()
    {
        var settings = """
            {
              // Written by Altinn Studio
              "pages": { "order": [ "ServiceTask" ], "pdfLayoutName": "PdfLayout" },
              "defaultDataType": "Model"
            }

            """;
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask")))
            .WithFile(
                "App/ui/PdfTask/Settings.json",
                [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(settings.Replace("\n", "\r\n"))]
            );
        app = WithTaskFolder(
            app,
            "PdfTask",
            settings: null,
            DesignerPage()
                .Replace(
                    """{ "size": "L", "id": "service-task-title", "type": "Heading",""",
                    """{ "type": "Heading", "id": "service-task-title", "size": "L",""",
                    StringComparison.Ordinal
                )
        );

        var run = await Migrate(app);

        Assert.Equal(StepStatus.Completed, run.Step("app.serviceTaskPages").Status);
        var expected = settings.Replace("[ \"ServiceTask\" ]", "[]", StringComparison.Ordinal).Replace("\n", "\r\n");
        Assert.Equal(
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(expected)],
            Bytes(run, "App/ui/PdfTask/Settings.json")
        );
        Assert.False(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
    }

    [Fact]
    public async Task TakesTheWaitingPageOfAV9PreviewOutOfTheOrderLikeAnyOtherPage()
    {
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask"))),
            "PdfTask",
            Settings(),
            PreviewWaitingPage
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(Settings(order: ""), run.Text("App/ui/PdfTask/Settings.json"));
        Assert.True(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.unlistedFailurePages", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Contains("[ServiceTask]", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("service_task_custom_pdf_default.title", "pdf.waiting.title")]
    [InlineData("\"buttonStyle\": \"secondary\"", "\"buttonStyle\": \"primary\"")]
    [InlineData(
        "{ \"id\": \"service-task-body\"",
        "{ \"id\": \"extra\", \"type\": \"Image\" },\n{ \"id\": \"service-task-body\""
    )]
    public async Task TakesAChangedPageOutOfTheOrderOfAPdfTaskThatHasAPdfLayout(string generated, string changed)
    {
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask"))),
            "PdfTask",
            Settings(),
            DesignerPage().Replace(generated, changed, StringComparison.Ordinal)
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(Settings(order: ""), run.Text("App/ui/PdfTask/Settings.json"));
        Assert.True(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
        var finding = Assert.Single(step.Findings);
        Assert.Contains(
            "Took the page(s) [ServiceTask] out of pages.order in ui/PdfTask and kept their layout files",
            finding.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("The PDF is unchanged.", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemovesTheGeneratedPageAndTakesTheOthersOutOfTheOrderOfAPdfTaskThatHasAPdfLayout()
    {
        var app = WithTaskFolder(
                TestApp.Empty().WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask"))),
                "PdfTask",
                Settings(order: "\"Intro\", \"ServiceTask\""),
                DesignerPage()
            )
            .WithFile(
                "App/ui/PdfTask/layouts/Intro.json",
                """{ "data": { "layout": [{ "id": "intro", "type": "Paragraph" }] } }"""
            );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(Settings(order: ""), run.Text("App/ui/PdfTask/Settings.json"));
        Assert.False(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
        Assert.True(Has(run, "App/ui/PdfTask/layouts/Intro.json"));
        Assert.Collection(
            step.Findings,
            f => Assert.Contains("Removed the page 'ServiceTask'", f.Message, StringComparison.Ordinal),
            f => Assert.Contains("Took the page(s) [Intro]", f.Message, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task LeavesATodoForThePagesOfAPdfTaskWithoutAPdfLayout()
    {
        const string settings = """{ "pages": { "order": ["Summary"] } }""";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask")))
            .WithFile("App/ui/PdfTask/Settings.json", settings)
            .WithFile(
                "App/ui/PdfTask/layouts/Summary.json",
                """{ "data": { "layout": [{ "id": "summary", "type": "Summary2" }] } }"""
            );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(settings, run.Text("App/ui/PdfTask/Settings.json"));
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.reviewPdfPages", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("PDF task 'PdfTask' lists the page(s) [Summary]", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TakesEveryPageOutOfTheOrderOfASubformPdfTask()
    {
        var app = WithTaskFolder(
                TestApp
                    .Empty()
                    .WithFile(
                        AppPaths.Process,
                        Process(Task("Task_1", "data"), ServiceTask("SubformPdf", "subformPdf"))
                    ),
                "SubformPdf",
                """{ "pages": { "order": ["Failed", "ServiceTask"] } }""",
                DesignerPage()
            )
            .WithFile(
                "App/ui/SubformPdf/layouts/Failed.json",
                """{ "data": { "layout": [{ "id": "failed", "type": "Paragraph" }] } }"""
            );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal("""{ "pages": { "order": [] } }""", run.Text("App/ui/SubformPdf/Settings.json"));
        Assert.False(Has(run, "App/ui/SubformPdf/layouts/ServiceTask.json"));
        Assert.True(Has(run, "App/ui/SubformPdf/layouts/Failed.json"));
        Assert.Collection(
            step.Findings,
            f => Assert.Contains("Removed the page 'ServiceTask'", f.Message, StringComparison.Ordinal),
            f =>
                Assert.Contains(
                    "Took the page(s) [Failed] out of pages.order in ui/SubformPdf",
                    f.Message,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task KeepsAGeneratedPageThatIsThePdfLayout()
    {
        const string settings = """{ "pages": { "pdfLayoutName": "ServiceTask", "order": ["ServiceTask"] } }""";
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask"))),
            "PdfTask",
            settings,
            DesignerPage()
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(settings, run.Text("App/ui/PdfTask/Settings.json"));
        Assert.True(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
        Assert.Contains("[ServiceTask]", Assert.Single(step.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesATodoForPagesInGroups()
    {
        const string settings =
            """{ "pages": { "pdfLayoutName": "PdfLayout", "groups": [{ "order": ["ServiceTask"] }] } }""";
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask"))),
            "PdfTask",
            settings,
            DesignerPage()
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(settings, run.Text("App/ui/PdfTask/Settings.json"));
        Assert.Contains("[ServiceTask]", Assert.Single(step.Findings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pdf", true)]
    [InlineData("pdf", false)]
    [InlineData("subformPdf", true)]
    [InlineData("fiksArkiv", false)]
    public async Task KeepsAPageUsedByBothTheOrderAndAGroup(string taskType, bool generated)
    {
        const string settings = """
            { "pages": {
              "pdfLayoutName": "PdfLayout",
              "order": ["ServiceTask"],
              "groups": [{ "order": ["ServiceTask"] }]
            } }
            """;
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(ServiceTask("Service", taskType))),
            "Service",
            settings,
            generated ? DesignerPage() : ""
        );
        var pageBefore = (
            UpgradeRun.Snapshot(app).Find(AppPath.Parse("App/ui/Service/layouts/ServiceTask.json"))
            ?? throw new InvalidOperationException("Missing page")
        ).Content.Bytes.ToArray();

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(settings, run.Text("App/ui/Service/Settings.json"));
        Assert.Equal(pageBefore, Bytes(run, "App/ui/Service/layouts/ServiceTask.json"));
        var finding = Assert.Single(step.Findings);
        Assert.Equal(FindingKind.Manual, finding.Kind);
        Assert.Contains("[ServiceTask]", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("eFormidling")]
    [InlineData("fiksArkiv")]
    [InlineData("myCustomTask")]
    public async Task RemovesTheGeneratedPageAndLeavesATodoForTheOthersInAnyServiceTask(string taskType)
    {
        var app = WithTaskFolder(
            TestApp
                .Empty()
                .WithFile(AppPaths.Process, Process(Task("Task_1", "data"), ServiceTask("Service", taskType))),
            "Service",
            """{ "pages": { "order": ["Waiting", "ServiceTask"] } }""",
            DesignerPage()
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal("""{ "pages": { "order": ["Waiting"] } }""", run.Text("App/ui/Service/Settings.json"));
        Assert.False(Has(run, "App/ui/Service/layouts/ServiceTask.json"));
        var removed = Assert.Single(step.Findings, f => f.Kind == FindingKind.Changed);
        Assert.Contains(
            $"so Service task 'Service' ({taskType}) would have shown it",
            removed.Message,
            StringComparison.Ordinal
        );
        var manual = Assert.Single(step.Findings, f => f.Kind == FindingKind.Manual);
        Assert.Contains(
            $"Service task 'Service' ({taskType}) lists the page(s) [Waiting]",
            manual.Message,
            StringComparison.Ordinal
        );
        Assert.Contains("read-only", manual.Message, StringComparison.Ordinal);
        Assert.Contains("otherwise empty pages.order", manual.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesATodoForTheGroupedPagesOfABuiltInServiceTaskWrittenAsATask()
    {
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(Task("Arkiv", "fiksArkiv"))),
            "Arkiv",
            """{ "pages": { "groups": [{ "order": ["Waiting"] }] } }""",
            PreviewWaitingPage
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains(
            "Service task 'Arkiv' (fiksArkiv) lists the page(s) [Waiting]",
            Assert.Single(step.Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesUserTasksAndServiceTasksWithoutPagesAlone()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                Process(
                    Task("Task_1", "data"),
                    Task("Signing", "signing"),
                    ServiceTask("EFormidling", "eFormidling"),
                    ServiceTask("NoFolder", "eFormidling"),
                    PdfServiceTask("AutoPdf"),
                    PdfServiceTask("PdfTask")
                )
            );
        app = WithTaskFolder(app, "Task_1", Settings(), DesignerPage());
        app = WithTaskFolder(app, "Signing", Settings(), DesignerPage());
        app = WithTaskFolder(app, "EFormidling", """{ "pages": { "order": [] } }""", DesignerPage());
        app = WithTaskFolder(app, "PdfTask", Settings(order: ""), DesignerPage());

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.True(Has(run, "App/ui/Task_1/layouts/ServiceTask.json"));
        Assert.True(Has(run, "App/ui/Signing/layouts/ServiceTask.json"));
        Assert.True(Has(run, "App/ui/EFormidling/layouts/ServiceTask.json"));
        Assert.True(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
    }

    [Theory]
    [InlineData("subformPdf")]
    [InlineData("eFormidling")]
    public async Task RemovesAFolderLeftWithOnlyItsSettings(string taskType)
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(ServiceTask("Service", taskType)))
            .WithFile("App/ui/Service/Settings.json", """{ "pages": { "order": ["ServiceTask"] } }""")
            .WithFile(
                "App/ui/Service/layouts/ServiceTask.json",
                $$"""{ "data": { "layout": [{{DesignerPage()}}] } }"""
            );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.False(Has(run, "App/ui/Service/Settings.json"));
        Assert.False(Has(run, "App/ui/Service/layouts/ServiceTask.json"));
        Assert.Equal(
            ["process.removedGeneratedPage", "process.removedServiceFolder"],
            step.Findings.Select(f => f.Code)
        );
        Assert.StartsWith(
            "Removed ui/Service, which held only its settings",
            step.Findings[1].Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task RemovesAnEmptyPage()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(ServiceTask("SubformPdf", "subformPdf")))
            .WithFile("App/ui/SubformPdf/Settings.json", """{ "pages": { "order": ["ServiceTask"] } }""")
            .WithFile("App/ui/SubformPdf/layouts/ServiceTask.json", """{ "data": { "layout": [] } }""");

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.False(Has(run, "App/ui/SubformPdf/Settings.json"));
        Assert.False(Has(run, "App/ui/SubformPdf/layouts/ServiceTask.json"));
        Assert.Equal(["process.removedEmptyPage", "process.removedServiceFolder"], step.Findings.Select(f => f.Code));
        Assert.StartsWith(
            "Removed the empty page 'ServiceTask' in ui/SubformPdf",
            step.Findings[0].Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("""{ "pages": { "pdfLayoutName": "PdfLayout", "order": [] } }""", null)]
    [InlineData("""{ "pages": { "order": [] } }""", "layouts/Notes.json")]
    public async Task KeepsAFolderThatNamesAPdfLayoutOrHoldsMore(string settings, string? otherFile)
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(ServiceTask("Service", "subformPdf")))
            .WithFile("App/ui/Service/Settings.json", settings);
        if (otherFile is not null)
            app = app.WithFile($"App/ui/Service/{otherFile}", """{ "data": { "layout": [] } }""");

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.True(Has(run, "App/ui/Service/Settings.json"));
    }

    [Theory]
    [InlineData("""{"sets":[{"id":"form","tasks":["PdfTask"]}]}""", true)]
    [InlineData("""{"sets":[{"id":"form","tasks":["Other"]}]}""", false)]
    [InlineData("""{"sets":[{"id":"PdfTask","tasks":["Other"]}]}""", true)]
    [InlineData("{", true)]
    public async Task ACustomPdfWithoutWaitingPagesOnlyWaitsForItsOwnMapping(string mapping, bool blocked)
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(PdfServiceTask("PdfTask")))
            .WithFile(AppPaths.LayoutSets, mapping)
            .WithFile("App/ui/PdfTask/Settings.json", Settings(order: ""))
            .WithFile("App/ui/PdfTask/layouts/PdfLayout.json", """{"data":{"layout":[]}}""");

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(blocked, step.Status is StepStatus.Manual or StepStatus.Blocked);
        Assert.Empty(step.ChangedFiles);
    }

    [Fact]
    public async Task WaitsForTheLayoutSetConversion()
    {
        var app = WithTaskFolder(
            TestApp
                .Empty()
                .WithFile(
                    AppPaths.Process,
                    Process(PdfServiceTask("PdfTask"), ServiceTask("EFormidling", "eFormidling"))
                )
                .WithFile(AppPaths.LayoutSets, """{ "sets": [] }"""),
            "PdfTask",
            Settings(),
            DesignerPage()
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.pendingServiceLayouts", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("[PdfTask, EFormidling]", finding.Message, StringComparison.Ordinal);
        Assert.Contains("layout-sets.json", finding.Message, StringComparison.Ordinal);
        Assert.True(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("eFormidling")]
    public async Task LeavesATodoForUnreadableSettingsPages(string taskType)
    {
        var app = WithTaskFolder(
            TestApp.Empty().WithFile(AppPaths.Process, Process(ServiceTask("Service", taskType))),
            "Service",
            """{ "pages": { "order": "not-an-array" } }""",
            DesignerPage()
        );

        var run = await Migrate(app);
        var step = run.Step("app.serviceTaskPages");

        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.unreadableServiceSettings", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("Could not read ui/Service/Settings.json", finding.Message, StringComparison.Ordinal);
        Assert.True(Has(run, "App/ui/Service/layouts/ServiceTask.json"));
    }

    [Fact]
    public async Task UpgradeOrder_RemovesThePageDesignerGeneratedForAPdfTaskInALayoutSetsApp()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Process, Process(Task("Task_1", "data"), PdfServiceTask("PdfTask")))
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"Model"}]}""")
            .WithFile(
                AppPaths.LayoutSets,
                """
                {
                  "sets": [
                    { "id": "form", "dataType": "Model", "tasks": ["Task_1"] },
                    { "id": "pdf", "dataType": "Model", "tasks": ["PdfTask"] }
                  ]
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile("App/ui/form/layouts/Page1.json", """{ "data": { "layout": [] } }""")
            .WithFile(
                "App/ui/pdf/Settings.json",
                """{ "pages": { "pdfLayoutName": "PdfLayout", "order": ["ServiceTask"] } }"""
            )
            .WithFile("App/ui/pdf/layouts/PdfLayout.json", """{ "data": { "layout": [] } }""")
            .WithFile(
                "App/ui/pdf/layouts/ServiceTask.json",
                """
                { "data": { "layout": [
                  { "size": "L", "id": "service-task-title", "type": "Header", "textResourceBindings": { "title": "service_task_custom_pdf_default.title" } },
                  { "id": "service-task-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.body" } },
                  { "id": "service-task-help-text", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.help_text" } },
                  { "id": "service-task-button-group", "type": "ButtonGroup", "children": ["service-task-retry-button", "service-task-back-button"] },
                  { "id": "service-task-retry-button", "type": "Button", "textResourceBindings": { "title": "service_task_custom_pdf_default.retry_button" } },
                  { "id": "service-task-back-button", "type": "ActionButton", "textResourceBindings": { "title": "service_task_custom_pdf_default.back_button" }, "action": "reject", "buttonStyle": "secondary" }
                ] } }
                """
            );

        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Project.Value, null),
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new Headings(),
            new ComponentFormProperties(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new TaskFolders(),
            new SubformPdfConfig(),
            new ServiceTaskPages()
        );

        var step = run.Step("app.serviceTaskPages");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Contains(
            step.Findings,
            f => f.Message.StartsWith("Removed the page 'ServiceTask'", StringComparison.Ordinal)
        );
        Assert.False(Has(run, AppPaths.LayoutSets));
        var pages = JsonNode.Parse(run.Text("App/ui/PdfTask/Settings.json"))?["pages"];
        Assert.Equal("""{"pdfLayoutName":"PdfLayout","order":[]}""", pages?.ToJsonString());
        Assert.False(Has(run, "App/ui/PdfTask/layouts/ServiceTask.json"));
        Assert.True(Has(run, "App/ui/PdfTask/layouts/PdfLayout.json"));
    }

    [Fact]
    public async Task UpgradeOrder_RewritesASubformPdfTaskAndRemovesItsGeneratedFolder()
    {
        var run = await RunSubformUpgrade(
            """
              { "size": "L", "id": "service-task-title", "type": "Header", "textResourceBindings": { "title": "service_task_custom_pdf_default.title" } },
              { "id": "service-task-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.body" } },
              { "id": "service-task-help-text", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.help_text" } },
              { "id": "service-task-button-group", "type": "ButtonGroup", "children": ["service-task-retry-button", "service-task-back-button"] },
              { "id": "service-task-retry-button", "type": "Button", "textResourceBindings": { "title": "service_task_custom_pdf_default.retry_button" } },
              { "id": "service-task-back-button", "type": "ActionButton", "textResourceBindings": { "title": "service_task_custom_pdf_default.back_button" }, "action": "reject", "buttonStyle": "secondary" },
              { "id": "Subform", "type": "Subform", "layoutSet": "subform", "hidden": true }
            """
        );

        Assert.Equal(StepStatus.Completed, run.Step("app.subformPdfConfig").Status);
        var process = run.Text(AppPaths.Process);
        Assert.Contains("<altinn:subformUiFolder>subform</altinn:subformUiFolder>", process, StringComparison.Ordinal);
        Assert.DoesNotContain("subformComponentId", process, StringComparison.Ordinal);
        Assert.False(Has(run, AppPaths.LayoutSets));
        var pagesStep = run.Step("app.serviceTaskPages");
        Assert.Equal(StepStatus.Completed, pagesStep.Status);
        Assert.Contains(
            pagesStep.Findings,
            f => f.Message.StartsWith("Removed ui/SubformPdf", StringComparison.Ordinal)
        );
        Assert.False(Has(run, "App/ui/SubformPdf/Settings.json"));
        Assert.False(Has(run, "App/ui/SubformPdf/layouts/ServiceTask.json"));
        Assert.False(Has(run, "App/ui/subform-pdf/Settings.json"));
        Assert.True(Has(run, "App/ui/subform/Settings.json"));
    }

    [Fact]
    public async Task UpgradeOrder_TakesAPageOfASubformPdfTaskOutOfItsOrderInThePageStep()
    {
        var run = await RunSubformUpgrade(
            """
            { "id": "Subform", "type": "Subform", "layoutSet": "subform", "hidden": true },
            { "id": "custom-text", "type": "Paragraph" }
            """
        );

        Assert.Equal(StepStatus.Completed, run.Step("app.subformPdfConfig").Status);
        var pagesStep = run.Step("app.serviceTaskPages");
        Assert.Equal(StepStatus.Completed, pagesStep.Status);
        var finding = Assert.Single(pagesStep.Findings);
        Assert.Equal(("process.unlistedFailurePages", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Contains("Took the page(s) [ServiceTask] out of pages.order", finding.Message, StringComparison.Ordinal);
        Assert.True(Has(run, "App/ui/SubformPdf/layouts/ServiceTask.json"));
    }

    private static Task<UpgradeRun> RunSubformUpgrade(string taskPageComponents)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                Process(
                    Task("Task_1", "data"),
                    """
                        <bpmn:serviceTask id="SubformPdf" name="SubformPdf">
                          <bpmn:extensionElements>
                            <altinn:taskExtension>
                              <altinn:taskType>subformPdf</altinn:taskType>
                              <altinn:subformPdfConfig>
                                <altinn:subformComponentId>Subform</altinn:subformComponentId>
                                <altinn:subformDataTypeId>SubformModel</altinn:subformDataTypeId>
                              </altinn:subformPdfConfig>
                            </altinn:taskExtension>
                          </bpmn:extensionElements>
                        </bpmn:serviceTask>
                    """
                )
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
                $$"""{ "data": { "layout": [{{taskPageComponents}}] } }"""
            );

        return UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Project.Value, null),
            new LayoutComponents(),
            new RuleConfigurations(),
            new OrganizationLookups(),
            new BindingNames(),
            new Headings(),
            new ComponentFormProperties(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new DataProcessing(),
            new TaskFolders(),
            new SubformPdfConfig(),
            new ServiceTaskPages()
        );
    }
}
