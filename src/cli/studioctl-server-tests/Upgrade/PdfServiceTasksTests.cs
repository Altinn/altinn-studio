using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.PdfTaskApp;

namespace Studioctl.Tests.Upgrade;

public sealed class PdfServiceTasksTests
{
    private const string DataTaskFolder = "App/ui/Task_1";
    private const string PdfTaskFolder = "App/ui/PdfTask_Task_1";
    private const string LayoutSchema =
        "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layout.schema.v1.json";

    private static readonly string[] _pageOrder =
    [
        "01_Intro",
        "02_Kontaktinformasjon",
        "03_Behovsbeskrivelse",
        "04_Brukerbehov",
        "05_Gevinstpotensial",
        "06_Innovasjonspotensiale",
        "07_Organisering",
        "08_Forankring",
        "09_EgneMidler",
        "99_Summary",
    ];

    private static readonly string[] _pdfReceiptComponents =
    [
        """{ "id": "pdf-instance", "type": "InstanceInformation" }""",
        """{ "id": "02PdfReceiptHeader", "type": "Header", "size": "h2", "textResourceBindings": { "title": "02Header" } }""",
        """{ "id": "02PdfReceiptContactInformation", "type": "Summary", "componentRef": "02ContactInformation" }""",
        """{ "id": "02PdfReceiptBusinessesHeader", "type": "Summary", "componentRef": "02CooperatingBusinessesHeader" }""",
        """{ "id": "02PdfReceiptBusinesses", "type": "Summary", "componentRef": "02CooperatingBusinesses", "excludedChildren": ["02CooperatingBusinessesSearch"] }""",
        .. _pageOrder[2..9]
            .Select(page =>
                $$"""{ "id": "{{page[..2]}}PdfReceiptPage", "type": "Summary2", "target": { "type": "page", "id": "{{page}}" } }"""
            ),
    ];

    private static string Layout(params IEnumerable<string> components) =>
        $$"""
            {
              "$schema": "{{LayoutSchema}}",
              "data": {
                "layout": [
            """
        + "\n"
        + string.Join(",\n", components.Select(c => "      " + c))
        + "\n"
        + """
                ]
              }
            }
            """;

    private static string LayoutSettings(
        string? pdfLayoutName = "\"pdfReceipt\"",
        string? defaultDataType = "datamodel",
        string? hideAppNameInPdf = null
    )
    {
        var order = string.Join(", ", _pageOrder.Select(page => $"\"{page}\""));
        var pdfLayout = pdfLayoutName is null ? "" : $",\n    \"pdfLayoutName\": {pdfLayoutName}";
        var hide = hideAppNameInPdf is null ? "" : $",\n    \"hideAppNameInPdf\": {hideAppNameInPdf}";
        var dataType = defaultDataType is null ? "" : $",\n  \"defaultDataType\": \"{defaultDataType}\"";
        return $$"""
            {
              "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layoutSettings.schema.v1.json",
              "pages": {
                "excludeFromPdf": ["01_Intro"],
                "order": [{{order}}],
                "showProgress": true{{pdfLayout}}{{hide}}
              }{{dataType}}
            }
            """;
    }

    private static TestApp WithTaskUi(TestApp app, string folder, string settings, params string[] extraPdfComponents)
    {
        app = app.WithFile($"{folder}/Settings.json", settings);
        foreach (var page in _pageOrder)
        {
            string[] components =
                page == "02_Kontaktinformasjon"
                    ?
                    [
                        """{ "id": "02ContactInformation", "type": "Group", "children": ["02NameContactperson"] }""",
                        """{ "id": "02NameContactperson", "type": "Input", "dataModelBindings": { "simpleBinding": "Kontaktperson.Navn" } }""",
                        """{ "id": "02CooperatingBusinessesHeader", "type": "Header", "size": "h3", "textResourceBindings": { "title": "02BusinessesHeader" } }""",
                        """{ "id": "02CooperatingBusinesses", "type": "RepeatingGroup", "children": ["02CooperatingBusinessesSearch"], "dataModelBindings": { "group": "Samarbeidspartnere" } }""",
                        """{ "id": "02CooperatingBusinessesSearch", "type": "Input", "dataModelBindings": { "simpleBinding": "Samarbeidspartnere.Sok" } }""",
                    ]
                    :
                    [
                        $$"""{ "id": "{{page[..2]}}Header", "type": "Header", "size": "h2", "textResourceBindings": { "title": "{{page}}.title" } }""",
                    ];
            app = app.WithFile($"{folder}/layouts/{page}.json", Layout(components));
        }

        byte[] receiptBytes =
        [
            0xEF,
            0xBB,
            0xBF,
            .. Encoding.UTF8.GetBytes(Layout([.. _pdfReceiptComponents, .. extraPdfComponents])),
        ];
        return app.WithFile($"{folder}/layouts/pdfReceipt.json", receiptBytes);
    }

    private static TestApp DataThenFeedbackApp() =>
        TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    """
                        {
                          "id": "ref-data-as-pdf",
                          "allowedContentTypes": ["application/pdf"],
                          "maxCount": 0,
                          "minCount": 0,
                          "enablePdfCreation": true
                        }
                    """,
                    """
                        {
                          "id": "datamodel",
                          "allowedContentTypes": ["application/xml"],
                          "appLogic": {
                            "autoCreate": true,
                            "classRef": "Altinn.App.Models.Form"
                          },
                          "taskId": "Task_1",
                          "maxCount": 1,
                          "minCount": 1,
                          "enablePdfCreation": true
                        }
                    """
                )
            )
            .WithFile(
                AppPaths.Process,
                Process(
                    StartEvent("StartEvent_1"),
                    Task("Task_1", "data"),
                    Task("Task_2", "feedback"),
                    EndEvent("EndEvent_1"),
                    Flow("SequenceFlow_1", "StartEvent_1", "Task_1"),
                    Flow("SequenceFlow_2", "Task_1", "Task_2"),
                    Flow("SequenceFlow_3", "Task_2", "EndEvent_1")
                )
            );

    private static Task<UpgradeRun> Migrate(TestApp app) => UpgradeRun.Of(app, new PdfServiceTasks());

    private static JsonNode ParseJson(string text) =>
        JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })
        ?? throw new InvalidOperationException("File holds no JSON");

    private static List<JsonNode> Components(UpgradeRun run, string path) =>
        ParseJson(run.Text(path))["data"]?["layout"]?.AsArray().OfType<JsonNode>().ToList()
        ?? throw new InvalidOperationException($"{path} is not a layout");

    private static JsonNode ComponentById(IEnumerable<JsonNode> components, string id) =>
        components.Single(c => c["id"]?.GetValue<string>() == id);

    private static bool HasAutoPdfTaskIds(XElement pdfTask) =>
        pdfTask.Descendants().Any(e => e.Name.LocalName == "autoPdfTaskIds");

    [Fact]
    public async Task PdfEnabledFormData_GetsPdfServiceTaskAndFlagStripped()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(FormDataType("model", "Task_1", enablePdfCreation: true), AttachmentDataType("file", false))
            )
            .WithFile(
                AppPaths.Process,
                Process(
                    StartEvent("StartEvent_1"),
                    Task("Task_1", "data"),
                    EndEvent("EndEvent_1"),
                    Flow("Flow_start", "StartEvent_1", "Task_1"),
                    Flow("Flow_end", "Task_1", "EndEvent_1")
                )
            );

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);

        var process = ProcessOf(run);
        var pdfTask = ElementById(process, "PdfTask_Task_1");
        Assert.NotNull(pdfTask);
        Assert.Equal("serviceTask", pdfTask.Name.LocalName);
        Assert.Equal("Lag PDF", pdfTask.Attribute("name")?.Value);
        Assert.Equal("pdf", pdfTask.Descendants().Single(e => e.Name.LocalName == "taskType").Value);
        Assert.Equal("Task_1", pdfTask.Descendants().Single(e => e.Name.LocalName == "taskId").Value);
        Assert.Equal("PdfTask_Task_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        Assert.Equal(
            "EndEvent_1",
            ElementById(process, "Flow_PdfTask_Task_1_to_EndEvent_1")?.Attribute("targetRef")?.Value
        );
        Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(""" "taskId":"Task_1" """)]
    [InlineData(""" "id":42, "taskIds":["Task_1"] """)]
    [InlineData(""" "id":"ok", "taskIds":["Task_1"] """)]
    [InlineData(""" "id":"model", "taskId":"Task_1", "taskIds":["Task_2"] """)]
    [InlineData(""" "id":"model", "taskId":"Task_1", "TaskId":"Task_1" """)]
    [InlineData(""" "id":"model", "taskIds":["Task_1"], "taskIds":["Task_1"] """)]
    [InlineData(""" "id":"model", "taskIds":["Task_1",null] """)]
    [InlineData(""" "id":"model", "taskId":false """)]
    [InlineData(""" "id":"model", "taskIds":["Task_1"], "EnablePdfCreation":false """)]
    [InlineData(""" "id":"model", "taskIds":["Task_1"], "AppLogic":{} """)]
    [InlineData(""" "id":"model", "taskIds":["Task_1"], "ID":"other" """)]
    public async Task UnresolvedMetadataKeepsAllFlagsAndTheProcess(string properties)
    {
        var metadata = $$$"""
            {
              "dataTypes":[
                {"id":"ok", "taskIds":["Task_1"], "enablePdfCreation":true, "appLogic":{"classRef":"OK","autoCreate":true}},
                {"enablePdfCreation":true, "appLogic":{"classRef":"Form","autoCreate":true}, {{{properties}}}}
              ]
            }
            """;
        var process = Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"));
        var app = TestApp.Empty().WithFile(AppPaths.Metadata, metadata).WithFile(AppPaths.Process, process);

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal("metadata.pdfBinding", Assert.Single(step.Findings).Code);
        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Equal(process, run.Text(AppPaths.Process));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommentsEscapesTrailingCommasAndEncodingSurviveTheMigration(bool bom)
    {
        const string source = """
            {
              "DataTypes": [
                /* keep this example
                   "enablePdfCreation": false,
                */
                {"ID":"model", "TaskIds":["Task_1",], "EnableP\u0064fCreation":true, "AppLogic":{"ClassRef":"A","AutoCreate":true}},
              ],
            }
            """;
        var bytes = Encoding.UTF8.GetBytes(source);
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes)
            .WithFile(
                AppPaths.Process,
                Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
            );

        var run = await Migrate(app);

        Assert.Equal(StepStatus.Completed, run.Step("app.pdfServiceTasks").Status);
        Assert.NotNull(ElementById(ProcessOf(run), "PdfTask_Task_1"));
        var updated = run.Bytes(AppPaths.Metadata);
        Assert.Equal(bom, updated is [0xEF, 0xBB, 0xBF, ..]);
        Assert.Equal(
            source.Replace("\"EnableP\\u0064fCreation\":true, ", "", StringComparison.Ordinal),
            run.Text(AppPaths.Metadata)
        );
    }

    [Fact]
    public async Task AttachmentAndTaskLessDataTypes_WereLegacyNoOps_GetNoPdfTask()
    {
        var process = Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"));
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    AttachmentDataType("file", enablePdfCreation: true),
                    """
                        {
                          "id": "stateless-model",
                          "enablePdfCreation": true,
                          "appLogic": {
                            "classRef": "Altinn.App.Models.Stateless"
                          }
                        }
                    """
                )
            )
            .WithFile(AppPaths.Process, process);

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(process, run.Text(AppPaths.Process));
        Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
        var warning = Assert.Single(step.Findings, f => f.Kind == FindingKind.Warning);
        Assert.Equal("pdf.unboundModel", warning.Code);
        Assert.Contains("no taskId", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TaskNotFoundInProcess_FlagIsKeptAndManualReported()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_Ghost", enablePdfCreation: true)))
            .WithFile(
                AppPaths.Process,
                Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
            );

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
        Assert.Contains(
            step.Findings,
            f => f.Code == "pdf.sourceCount" && f.Message.Contains("Task_Ghost", StringComparison.Ordinal)
        );
        Assert.Contains(step.Findings, f => f.Kind == FindingKind.Manual && f.Code == "pdf.insertTasks");
    }

    [Fact]
    public async Task AmbiguousOutgoingFlows_FlagIsKeptAndWarned()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(
                AppPaths.Process,
                Process(
                    Task("Task_1", "data"),
                    Flow("Flow_a", "Task_1", "EndEvent_1"),
                    Flow("Flow_b", "Task_1", "EndEvent_2"),
                    EndEvent("EndEvent_1"),
                    EndEvent("EndEvent_2")
                )
            );

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
        Assert.Contains(
            step.Findings,
            f =>
                f.Code == "pdf.outgoingFlows"
                && f.Message.Contains("2 outgoing sequence flows", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task AlreadyMigratedTask_CountsAsSatisfied_FlagIsStrippedWithoutRewritingProcess()
    {
        var bpmn = Process(
            Task("Task_1", "data"),
            PdfServiceTask("PdfTask_Task_1"),
            Flow("Flow_end", "Task_1", "PdfTask_Task_1"),
            Flow("Flow_pdf", "PdfTask_Task_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Contains(step.Findings, f => f.Code == "pdf.alreadyPresent");
        Assert.Equal(bpmn, run.Text(AppPaths.Process));
        Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    private static string SharedGatewayProcess(string? gateway = null) =>
        Process(
            Task("A", "data"),
            Task("B", "data"),
            gateway ?? Gateway("Gateway_1"),
            Flow("From_A", "A", "Gateway_1"),
            Flow("From_B", "B", "Gateway_1"),
            ConditionalFlow("Yes", "Gateway_1", "End", """["equals",["dataModel","done"],true]"""),
            EndEvent("End")
        );

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("alpha", false)]
    [InlineData("alpha", true)]
    public async Task SharedGateway_UsesTheOnlyKnownModelInEitherMetadataOrder(string? modelA, bool reverse)
    {
        var a = FormDataType("alpha", "A");
        var b = FormDataType("beta", "B");
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, reverse ? Metadata(b, a) : Metadata(a, b))
            .WithFile(AppPaths.Process, SharedGatewayProcess())
            .WithFile("App/ui/A/Settings.json", LayoutSettings(pdfLayoutName: null, defaultDataType: modelA))
            .WithFile("App/ui/B/Settings.json", """{"defaultDataType":"beta"}""");

        var run = await Migrate(app);

        Assert.NotNull(ElementById(ProcessOf(run), "PdfTask_A"));
        Assert.NotNull(ElementById(ProcessOf(run), "PdfTask_B"));
        var warning = Assert.Single(run.Findings, f => f.Code is "pdf.pinnedGatewayModel" or "pdf.unknownGatewayModel");
        Assert.Contains("Gateway_1", warning.Message, StringComparison.Ordinal);
        if (modelA is null)
        {
            Assert.Equal("beta", PinnedDataType(run));
            Assert.Equal("pdf.pinnedGatewayModel", warning.Code);
            Assert.Contains("no UI model for [A]", warning.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(PinnedDataType(run));
            Assert.Equal("pdf.unknownGatewayModel", warning.Code);
            Assert.Contains("A, B", warning.Message, StringComparison.Ordinal);
            Assert.Contains("name the data types in the conditions", warning.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("App/ui/A/Settings.json", """{"defaultDataType":"alpha","DefaultDataType":"beta"}""")]
    [InlineData(
        "App/ui/layout-sets.json",
        """
            {"sets":[
                {"id":"formB","dataType":"beta","tasks":["B"]},
                {"id":"formA","dataType":12,"tasks":["A"]}
            ]}
            """
    )]
    public async Task SharedGateway_UnreadableModelOnAnotherPathBlocksTheBinding(string file, string content)
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("beta", "B")))
            .WithFile(AppPaths.Process, SharedGatewayProcess())
            .WithFile("App/ui/B/Settings.json", """{"defaultDataType":"beta"}""")
            .WithFile(file, content);

        var run = await Migrate(app);

        Assert.Null(PinnedDataType(run));
        Assert.Contains(run.Findings, f => f.Code == "pdf.unknownGatewayModel");
        var warning = Assert.Single(run.Findings, f => f.Code == "process.unreadableModelSettings");
        Assert.Equal(file, Assert.Single(warning.Evidence).Path.Value);
    }

    [Theory]
    [InlineData(true, "alpha", "alpha")]
    [InlineData(false, "alpha", "alpha")]
    [InlineData(false, "beta", null)]
    public async Task SharedGateway_RequiresAgreementEvenWhenOnlyOneTaskGetsAPdf(
        bool pdfForB,
        string modelB,
        string? expected
    )
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("alpha", "A"), FormDataType("beta", "B", pdfForB)))
            .WithFile(AppPaths.Process, SharedGatewayProcess())
            .WithFile(
                AppPaths.LayoutSets,
                $$"""
                {"sets":[
                    {"id":"formA","dataType":"alpha","tasks":["A"]},
                    {"id":"formB","dataType":"{{modelB}}","tasks":["B"]}
                ]}
                """
            );

        var run = await Migrate(app);

        Assert.Equal(expected, PinnedDataType(run));
        var finding = Assert.Single(run.Findings, f => f.Code is "pdf.pinnedGatewayModel" or "pdf.unknownGatewayModel");
        Assert.Equal(expected is null ? "pdf.unknownGatewayModel" : "pdf.pinnedGatewayModel", finding.Code);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("alpha", "beta", null)]
    [InlineData(null, "beta", "beta")]
    public async Task SharedGateway_EFormidlingKeepsTheDecisionMadeBeforeInsertingPdfs(
        string? modelA,
        string? modelB,
        string? expected
    )
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                $$"""
                {
                    "id": "ttd/myapp",
                    "eFormidling": { "sendAfterTaskId": "B", "receiver": "910075918" },
                    "dataTypes": [{{FormDataType("alpha", "A")}}, {{FormDataType("beta", "B")}}]
                }
                """
            )
            .WithFile(AppPaths.Process, SharedGatewayProcess())
            .WithFile("App/ui/A/Settings.json", LayoutSettings(defaultDataType: modelA))
            .WithFile("App/ui/A/layouts/pdfReceipt.json", Layout(_pdfReceiptComponents))
            .WithFile("App/ui/B/Settings.json", LayoutSettings(pdfLayoutName: null, defaultDataType: modelB));

        var run = await UpgradeRun.Of(app, new PdfServiceTasks(), new EFormidlingServiceTasks());

        Assert.NotNull(ElementById(ProcessOf(run), "EFormidlingTask_B"));
        Assert.Equal(expected, PinnedDataType(run));
        Assert.Single(run.Findings, f => f.Code.EndsWith("GatewayModel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SharedGatewayWithExplicitDataType_IsLeftUntouched()
    {
        const string gateway = """
                <bpmn:exclusiveGateway id="Gateway_1">
                  <bpmn:extensionElements>
                    <altinn:gatewayExtension>
                      <altinn:connectedDataTypeId>other-model</altinn:connectedDataTypeId>
                    </altinn:gatewayExtension>
                  </bpmn:extensionElements>
                </bpmn:exclusiveGateway>
            """;
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("alpha", "A"), FormDataType("beta", "B")))
            .WithFile(AppPaths.Process, SharedGatewayProcess(gateway))
            .WithFile("App/ui/A/Settings.json", """{"defaultDataType":"alpha"}""")
            .WithFile("App/ui/B/Settings.json", """{"defaultDataType":"beta"}""");

        var run = await Migrate(app);

        Assert.Equal("other-model", PinnedDataType(run));
        Assert.DoesNotContain(run.Findings, f => f.Code is "pdf.pinnedGatewayModel" or "pdf.unknownGatewayModel");
    }

    [Theory]
    [InlineData("App/ui/Task_1/Settings.json", """{ "defaultDataType": "model" }""")]
    [InlineData("App/ui/Task_1/Settings.json", """{ "DefaultDataType": "model" }""")]
    [InlineData(
        "App/ui/layout-sets.json",
        """{ "sets": [{ "id": "form", "dataType": "model", "tasks": ["Task_1"] }] }"""
    )]
    public async Task DownstreamGateway_IsPinnedToTheDataModelOfTheTasksUiSettings(string file, string content)
    {
        var run = await Migrate(AppWithConditionalGateway().WithFile(file, content));

        Assert.Equal("model", PinnedDataType(run));
        Assert.Contains(run.Step("app.pdfServiceTasks").Findings, f => f.Code == "pdf.pinnedGatewayModel");
    }

    [Theory]
    [InlineData("""{"sets":[{"id":"form","tasks":["Task_1"]}]}""")]
    [InlineData("""{"sets":[{"id":"form","dataType":"model","tasks":["Task_2"]}]}""")]
    public async Task DownstreamGateway_IgnoresTheTaskFolderWhenTheLayoutSetsNameNoModelForTheTask(string layoutSets)
    {
        var app = AppWithConditionalGateway()
            .WithFile(AppPaths.LayoutSets, layoutSets)
            .WithFile("App/ui/Task_1/Settings.json", """{"defaultDataType":"receipt"}""");

        var run = await Migrate(app);

        Assert.Null(PinnedDataType(run));
        Assert.Contains(run.Findings, f => f.Code == "pdf.unknownGatewayModel");
    }

    [Fact]
    public async Task GatewayKeepsTheLayoutSetModelAfterResolvingATaskFolderCollision()
    {
        const string settings = "App/ui/Task_1/Settings.json";
        var app = AppWithConditionalGateway()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/form/layouts/Page.json", Layout())
            .WithFile(settings, """{"defaultDataType":"receipt"}""");
        var upgrade = new V8ToV9Upgrade();
        var first = await UpgradeRun.Of(V8App.Upgradable(app), [.. upgrade.Migrations()]);
        Assert.Contains(first.Step("layouts.tasks").Findings, f => f.Code == "layouts.destinationCollision");
        Assert.Equal("model", PinnedDataType(first));

        var again = await UpgradeRun.Of(first.Result.Without(AppPath.Parse(settings)), [.. upgrade.Migrations()]);
        Assert.False(again.Has(AppPaths.LayoutSets));
        Assert.Equal("model", PinnedDataType(again));
    }

    private static string? PinnedDataType(UpgradeRun run) =>
        (ElementById(ProcessOf(run), "Gateway_1") ?? throw new InvalidOperationException("No gateway"))
            .Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "connectedDataTypeId")
            ?.Value;

    private static TestApp AppWithConditionalGateway() =>
        TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    FormDataType("receipt", "Task_1", enablePdfCreation: true),
                    FormDataType("model", "Task_1", enablePdfCreation: false)
                )
            )
            .WithFile(
                AppPaths.Process,
                Process(
                    Task("Task_1", "data"),
                    Gateway("Gateway_1"),
                    Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                    ConditionalFlow(
                        "Flow_yes",
                        "Gateway_1",
                        "EndEvent_1",
                        "[\"equals\", [\"dataModel\", \"done\"], true]"
                    ),
                    ConditionalFlow(
                        "Flow_no",
                        "Gateway_1",
                        "EndEvent_2",
                        "[\"equals\", [\"dataModel\", \"done\"], false]"
                    ),
                    EndEvent("EndEvent_1"),
                    EndEvent("EndEvent_2")
                )
            );

    [Theory]
    [InlineData(" ")]
    [InlineData("")]
    [InlineData(null)]
    public async Task MissingDefaultDataType_LeavesGatewayUnpinnedAndWarnsAboutTheCustomPdfFolderModel(
        string? blankDataType
    )
    {
        var app = AppWithConditionalGateway()
            .WithFile("App/ui/Task_1/Settings.json", LayoutSettings(defaultDataType: blankDataType))
            .WithFile("App/ui/Task_1/layouts/pdfReceipt.json", Layout(_pdfReceiptComponents));

        var run = await Migrate(app);

        Assert.Null(PinnedDataType(run));
        var warning = Assert.Single(run.Step("app.pdfServiceTasks").Findings, f => f.Code == "pdf.unknownGatewayModel");
        Assert.Contains("connectedDataTypeId", warning.Message, StringComparison.Ordinal);
        Assert.Contains("custom PDF", warning.Message, StringComparison.Ordinal);
        var pdfSettings = JsonNode.Parse(run.Text($"{PdfTaskFolder}/Settings.json"))?.AsObject();
        Assert.NotNull(pdfSettings);
        Assert.Equal("receipt", pdfSettings["defaultDataType"]?.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessFileBom_IsPreserved(bool bom)
    {
        var bpmn = Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"));
        var bytes = Encoding.UTF8.GetBytes(bpmn);
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes);

        var run = await Migrate(app);
        Assert.Equal(bom, run.Bytes(AppPaths.Process) is [0xEF, 0xBB, 0xBF, ..]);
    }

    [Theory]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]
    public async Task ProcessFileLineEndingsAndTrailingNewline_ArePreserved(string newline, bool trailing)
    {
        var bpmn =
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
                .ReplaceLineEndings(newline) + (trailing ? newline : "");
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        var after = run.Text(AppPaths.Process);
        Assert.Contains("PdfTask_Task_1", after, StringComparison.Ordinal);
        if (newline == "\r\n")
            Assert.DoesNotContain('\n', after.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        else
            Assert.DoesNotContain('\r', after);
        Assert.Equal(trailing, after.EndsWith('\n'));
    }

    [Fact]
    public async Task UnreadableProcessOrMetadataBlocksTheMigrationWithoutTouchingFiles()
    {
        var badXml = "<root><child></root>";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, badXml);

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Blocked, run.Step("app.pdfServiceTasks").Status);
        Assert.Equal(badXml, run.Text(AppPaths.Process));
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MultipleProcessElementsBlocksTheMigrationWithoutTouchingFiles()
    {
        var bpmn = """
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" id="Definitions_1" targetNamespace="http://bpmn.io/schema/bpmn">
              <bpmn:process id="Process_1">
                <bpmn:task id="Task_1" />
                <bpmn:endEvent id="EndEvent_1" />
                <bpmn:sequenceFlow id="Flow_end" sourceRef="Task_1" targetRef="EndEvent_1" />
              </bpmn:process>
              <bpmn:process id="Process_2" />
            </bpmn:definitions>
            """;
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Blocked, run.Step("app.pdfServiceTasks").Status);
        Assert.Equal(bpmn, run.Text(AppPaths.Process));
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DuplicateTaskIds_WarnsAndKeepsFlag_ProcessUntouched()
    {
        var bpmn = Process(
            Task("Task_1", "data"),
            Task("Task_1", "data"),
            Flow("Flow_end", "Task_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Manual, run.Step("app.pdfServiceTasks").Status);
        Assert.Contains(
            run.Findings,
            f => f.Code == "pdf.sourceCount" && f.Message.Contains("occurs 2 times", StringComparison.Ordinal)
        );
        Assert.Equal(bpmn, run.Text(AppPaths.Process));
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TaskIdRefersToNonTaskElement_IsSkippedAndFlagKept()
    {
        var bpmn = Process(
            Task("Task_1", "data"),
            Gateway("Gateway_1"),
            Flow("Flow_to_gw", "Task_1", "Gateway_1"),
            Flow("Flow_end", "Gateway_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Gateway_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Manual, run.Step("app.pdfServiceTasks").Status);
        Assert.Contains(run.Findings, f => f.Code == "pdf.invalidSource");
        Assert.Equal(bpmn, run.Text(AppPaths.Process));
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExistingPdfTaskIdCollidesWithNonPdfElement_IsSkippedAndFlagKept()
    {
        var bpmn = Process(
            Task("Task_1", "data"),
            Task("PdfTask_Task_1", "data"),
            Flow("Flow_end", "Task_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Manual, run.Step("app.pdfServiceTasks").Status);
        Assert.Contains(run.Findings, f => f.Code == "pdf.taskIdCollision");
        Assert.Equal(bpmn, run.Text(AppPaths.Process));
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExistingNewFlowIdCollision_IsSkippedAndFlagKept()
    {
        var bpmn = Process(
            StartEvent("StartEvent_1"),
            Task("Task_1", "data"),
            EndEvent("EndEvent_1"),
            Flow("Flow_start", "StartEvent_1", "Task_1"),
            Flow("Flow_end", "Task_1", "EndEvent_1"),
            Flow("Flow_PdfTask_Task_1_to_EndEvent_1", "StartEvent_1", "EndEvent_1")
        );
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, Metadata(FormDataType("model", "Task_1", enablePdfCreation: true)))
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Manual, run.Step("app.pdfServiceTasks").Status);
        Assert.Contains(run.Findings, f => f.Code == "pdf.flowIdCollision");
        Assert.Equal(bpmn, run.Text(AppPaths.Process));
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData("\"enablePdfCreation\": false,", false, true)]
    [InlineData("\"EnablePdfCreation\": true,", true, true)]
    public async Task FormDataFlagValueAndCasingControlPdfCreation(string flag, bool addsPdf, bool stripsFlag)
    {
        var metadata = Metadata(
            $$"""
                {
                  "id": "model",
                  "taskId": "Task_1",
                  {{flag}}
                  "appLogic": { "autoCreate": true, "classRef": "Altinn.App.Models.model" }
                }
            """
        );
        var bpmn = Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"));
        var app = TestApp.Empty().WithFile(AppPaths.Metadata, metadata).WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Completed, run.Step("app.pdfServiceTasks").Status);
        Assert.Equal(addsPdf, ElementById(ProcessOf(run), "PdfTask_Task_1") is not null);
        if (!addsPdf)
            Assert.Equal(bpmn, run.Text(AppPaths.Process));
        if (stripsFlag)
            Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.OrdinalIgnoreCase);
        else
            Assert.Equal(metadata, run.Text(AppPaths.Metadata));
    }

    [Fact]
    public async Task ResumedUpgradeUsesEveryTaskInTaskIdsAndIgnoresUnrelatedConflict()
    {
        var metadata = """
            {"dataTypes":[
                {"id":"other","taskId":"A","taskIds":["B"]},
                {"id":"model","taskIds":["Task_1","Task_2"],"enablePdfCreation":true,"appLogic":{"classRef":"Model","autoCreate":true}}
            ]}
            """;
        var bpmn = Process(
            Task("Task_1", "data"),
            Task("Task_2", "data"),
            EndEvent("EndEvent_1"),
            Flow("Flow_1", "Task_1", "Task_2"),
            Flow("Flow_2", "Task_2", "EndEvent_1")
        );
        var app = TestApp.Empty().WithFile(AppPaths.Metadata, metadata).WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        var process = ProcessOf(run);
        Assert.NotNull(ElementById(process, "PdfTask_Task_1"));
        Assert.NotNull(ElementById(process, "PdfTask_Task_2"));
        Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TaskWithCustomPdfLayout_GetsOwnLayoutSetWithRetargetedSummaries_AndSourceLayoutRemoved()
    {
        var app = WithTaskUi(
            DataThenFeedbackApp(),
            DataTaskFolder,
            LayoutSettings(hideAppNameInPdf: "true"),
            """{ "id": "all-pages", "type": "Summary2" }""",
            """{ "id": "own-page-summary", "type": "Summary2", "target": { "type": "page", "id": "pdfReceipt" } }""",
            """{ "id": "own-comp-summary", "type": "Summary2", "target": { "type": "component", "id": "02PdfReceiptHeader" } }""",
            """{ "id": "legacy-with-dropped", "type": "Summary", "componentRef": "02ContactInformation", "display": { "hideChangeButton": true }, "largeGroup": true }"""
        );

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Completed, step.Status);
        var pdfTask =
            ElementById(ProcessOf(run), "PdfTask_Task_1") ?? throw new InvalidOperationException("No pdf task");
        Assert.False(HasAutoPdfTaskIds(pdfTask));

        // Own layout set has only Settings.json and layouts/pdfReceipt.json
        Assert.True(run.Has($"{PdfTaskFolder}/Settings.json"));
        Assert.True(run.Has($"{PdfTaskFolder}/layouts/pdfReceipt.json"));
        Assert.False(run.Has($"{PdfTaskFolder}/layouts/01_Intro.json"));

        // Settings preserve hideAppNameInPdf and set empty pages.order + defaultDataType
        var pdfSettings = ParseJson(run.Text($"{PdfTaskFolder}/Settings.json"));
        Assert.Equal("pdfReceipt", pdfSettings["pages"]?["pdfLayoutName"]?.GetValue<string>());
        Assert.Empty(pdfSettings["pages"]?["order"]?.AsArray() ?? throw new InvalidOperationException("No order"));
        Assert.Equal(true, pdfSettings["pages"]?["hideAppNameInPdf"]?.GetValue<bool>());
        Assert.Equal("datamodel", pdfSettings["defaultDataType"]?.GetValue<string>());

        // Layout keeps BOM, retargets Summary2, converts Summary, leaves self-targets alone
        Assert.True(run.Bytes($"{PdfTaskFolder}/layouts/pdfReceipt.json") is [0xEF, 0xBB, 0xBF, ..]);
        var comps = Components(run, $"{PdfTaskFolder}/layouts/pdfReceipt.json");
        Assert.Equal("Task_1", ComponentById(comps, "03PdfReceiptPage")["target"]?["taskId"]?.GetValue<string>());
        Assert.Equal("layoutSet", ComponentById(comps, "all-pages")["target"]?["type"]?.GetValue<string>());
        Assert.Equal("Task_1", ComponentById(comps, "all-pages")["target"]?["taskId"]?.GetValue<string>());
        Assert.Null(ComponentById(comps, "own-page-summary")["target"]?["taskId"]);
        Assert.Null(ComponentById(comps, "own-comp-summary")["target"]?["taskId"]);

        var converted = ComponentById(comps, "02PdfReceiptBusinesses");
        Assert.Equal("Summary2", converted["type"]?.GetValue<string>());
        Assert.Equal("02CooperatingBusinesses", converted["target"]?["id"]?.GetValue<string>());
        Assert.Equal("Task_1", converted["target"]?["taskId"]?.GetValue<string>());
        Assert.Equal("02CooperatingBusinessesSearch", converted["overrides"]?[0]?["componentId"]?.GetValue<string>());
        Assert.Equal(true, converted["overrides"]?[0]?["hidden"]?.GetValue<bool>());

        var droppedComp = ComponentById(comps, "legacy-with-dropped");
        Assert.Null(droppedComp["display"]);
        Assert.Null(droppedComp["largeGroup"]);

        // Source PDF layout removed and pdfLayoutName stripped from Task_1/Settings.json
        Assert.False(run.Has($"{DataTaskFolder}/layouts/pdfReceipt.json"));
        Assert.Null(ParseJson(run.Text($"{DataTaskFolder}/Settings.json"))["pages"]?["pdfLayoutName"]);

        Assert.Contains(
            step.Findings,
            f =>
                f.Code == "pdf.createdLayoutSet"
                && f.Message.Contains("Removed pdfLayoutName", StringComparison.Ordinal)
        );
        var convFinding = Assert.Single(step.Findings, f => f.Code == "pdf.convertedSummaries");
        Assert.Contains("excludedChildren became overrides", convFinding.Message, StringComparison.Ordinal);
        Assert.Contains("Dropped display, largeGroup", convFinding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomPdfLayoutWithUnsupportedComponent_CopiesTaskFolder_AndSecondRunKeepsReviewingUntilFixed()
    {
        var app = WithTaskUi(
            DataThenFeedbackApp(),
            DataTaskFolder,
            LayoutSettings(),
            """{ "id": "nav", "type": "NavigationBar" }"""
        );

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Manual, step.Status);
        var manual = Assert.Single(step.Findings, f => f.Kind == FindingKind.Manual);
        Assert.Equal("pdf.reviewCopiedFolder", manual.Code);
        Assert.Contains("NavigationBar", manual.Message, StringComparison.Ordinal);
        Assert.True(run.Has($"{PdfTaskFolder}/layouts/01_Intro.json"));
        Assert.Empty(
            ParseJson(run.Text($"{PdfTaskFolder}/Settings.json"))["pages"]?["order"]?.AsArray()
                ?? throw new InvalidOperationException("No order")
        );
        Assert.False(run.Has($"{DataTaskFolder}/layouts/pdfReceipt.json"));
        Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);

        // Second run on the copied folder still reminds the developer.
        var secondRun = await UpgradeRun.Of(run.Result, new PdfServiceTasks());
        Assert.Equal(StepStatus.Manual, secondRun.Step("app.pdfServiceTasks").Status);
        Assert.Equal("pdf.reviewCopiedFolder", Assert.Single(secondRun.Step("app.pdfServiceTasks").Findings).Code);
    }

    [Theory]
    [InlineData(
        """{ "id": "h", "type": "Paragraph", "hidden": ["equals", ["component", "02NameContactperson"], "x"] }""",
        "refers to component '02NameContactperson'"
    )]
    [InlineData(
        """{ "id": "h", "type": "Paragraph", "textResourceBindings": { "title": ["linkToPage", "go", "01_Intro"] } }""",
        "links to page '01_Intro'"
    )]
    [InlineData(
        """{ "id": "h", "type": "Paragraph", "hidden": ["equals", ["component", ["dataModel", "x"]], "y"] }""",
        "cannot resolve"
    )]
    public async Task CustomPdfLayoutWithCrossFolderExpressionReference_CopiesTaskFolder(
        string component,
        string expectedBlocker
    )
    {
        var app = WithTaskUi(DataThenFeedbackApp(), DataTaskFolder, LayoutSettings(), component);

        var run = await Migrate(app);
        var manual = Assert.Single(run.Step("app.pdfServiceTasks").Findings, f => f.Code == "pdf.reviewCopiedFolder");
        Assert.Contains(expectedBlocker, manual.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomPdfLayoutWithGroupsInSettings_CopyRemovesGroupsAndEmptiesOrder()
    {
        var settingsWithGroups = """
            {
              "pages": {
                "groups": [{ "order": ["01_Intro", "02_Kontaktinformasjon"] }],
                "pdfLayoutName": "pdfReceipt"
              },
              "defaultDataType": "datamodel"
            }
            """;
        var app = WithTaskUi(
            DataThenFeedbackApp(),
            DataTaskFolder,
            settingsWithGroups,
            """{ "id": "nav", "type": "NavigationBar" }"""
        );

        var run = await Migrate(app);
        var copiedSettings = ParseJson(run.Text($"{PdfTaskFolder}/Settings.json"));
        Assert.Null(copiedSettings["pages"]?["groups"]);
        Assert.Empty(copiedSettings["pages"]?["order"]?.AsArray() ?? throw new InvalidOperationException("No order"));
    }

    [Fact]
    public async Task SourcePdfLayoutKeptWhenListedInPageOrderOrReferencedByCode()
    {
        // Listed in pages.order
        var listedSettings = LayoutSettings()
            .Replace("\"99_Summary\"", "\"99_Summary\", \"pdfReceipt\"", StringComparison.Ordinal);
        var listedApp = WithTaskUi(DataThenFeedbackApp(), DataTaskFolder, listedSettings);
        var listedRun = await Migrate(listedApp);
        Assert.True(listedRun.Has($"{DataTaskFolder}/layouts/pdfReceipt.json"));
        Assert.Equal(
            "pdfReceipt",
            ParseJson(listedRun.Text($"{DataTaskFolder}/Settings.json"))["pages"]?["pdfLayoutName"]?.GetValue<string>()
        );
        Assert.Contains(
            listedRun.Findings,
            f =>
                f.Code == "pdf.createdLayoutSet"
                && f.Message.Contains("one of the task's pages too", StringComparison.Ordinal)
        );

        // Referenced in C# code
        var referencedApp = WithTaskUi(DataThenFeedbackApp(), DataTaskFolder, LayoutSettings())
            .WithFile("App/logic/PdfRef.cs", "class PdfRef { const string Name = \"pdfReceipt\"; }");
        var referencedRun = await Migrate(referencedApp);
        Assert.True(referencedRun.Has($"{DataTaskFolder}/layouts/pdfReceipt.json"));
        Assert.Contains(
            referencedRun.Findings,
            f =>
                f.Code == "pdf.createdLayoutSet"
                && f.Message.Contains("App/logic/PdfRef.cs refers to 'pdfReceipt'", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task MissingLayoutOrInvalidLayoutNameOrPendingLayoutSet_SkipsAndKeepsFlag()
    {
        // Missing layout file
        var missingApp = DataThenFeedbackApp()
            .WithFile($"{DataTaskFolder}/Settings.json", LayoutSettings(pdfLayoutName: "\"doesNotExist\""));
        var missingRun = await Migrate(missingApp);
        Assert.Equal(StepStatus.Manual, missingRun.Step("app.pdfServiceTasks").Status);
        Assert.Contains(missingRun.Findings, f => f.Code == "pdf.missingLayout");
        Assert.Contains("enablePdfCreation", missingRun.Text(AppPaths.Metadata), StringComparison.Ordinal);

        // Invalid pdfLayoutName (non-string)
        var invalidApp = DataThenFeedbackApp()
            .WithFile($"{DataTaskFolder}/Settings.json", LayoutSettings(pdfLayoutName: "42"));
        var invalidRun = await Migrate(invalidApp);
        Assert.Equal(StepStatus.Manual, invalidRun.Step("app.pdfServiceTasks").Status);
        Assert.Contains(invalidRun.Findings, f => f.Code == "pdf.invalidLayoutName");

        // Pending layout-sets.json
        var pendingApp = WithTaskUi(DataThenFeedbackApp(), "App/ui/form", LayoutSettings())
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"datamodel","tasks":["Task_1"]}]}""");
        var pendingRun = await Migrate(pendingApp);
        Assert.Equal(StepStatus.Manual, pendingRun.Step("app.pdfServiceTasks").Status);
        Assert.Contains(pendingRun.Findings, f => f.Code == "pdf.pendingLayoutSet");
    }

    [Fact]
    public async Task OccupiedPdfTaskFolder_SkipsAndKeepsFlag()
    {
        var app = WithTaskUi(DataThenFeedbackApp(), DataTaskFolder, LayoutSettings())
            .WithFile($"{PdfTaskFolder}/extra.txt", "keep me");

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Manual, run.Step("app.pdfServiceTasks").Status);
        Assert.Contains(run.Findings, f => f.Code == "pdf.occupiedTaskFolder");
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExistingPdfTaskWithoutFolder_ReportsExistingTaskIgnoresLayout()
    {
        var app = WithTaskUi(DataThenFeedbackApp(), DataTaskFolder, LayoutSettings())
            .WithFile(
                AppPaths.Process,
                Process(
                    StartEvent("StartEvent_1"),
                    Task("Task_1", "data"),
                    PdfServiceTask("PdfTask_Task_1", autoPdfTaskId: "Task_1"),
                    Task("Task_2", "feedback"),
                    EndEvent("EndEvent_1"),
                    Flow("SequenceFlow_1", "StartEvent_1", "Task_1"),
                    Flow("SequenceFlow_2", "Task_1", "PdfTask_Task_1"),
                    Flow("Flow_PdfTask_Task_1_to_Task_2", "PdfTask_Task_1", "Task_2"),
                    Flow("SequenceFlow_3", "Task_2", "EndEvent_1")
                )
            );

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Manual, run.Step("app.pdfServiceTasks").Status);
        Assert.Contains(run.Findings, f => f.Code == "pdf.existingTaskIgnoresLayout");
    }

    [Fact]
    public async Task StandaloneCustomPdf_IsNotFlaggedAsCopy()
    {
        var app = WithTaskUi(DataThenFeedbackApp(), DataTaskFolder, LayoutSettings());
        var first = await Migrate(app);
        Assert.Equal(StepStatus.Completed, first.Step("app.pdfServiceTasks").Status);

        // Replace pdfReceipt with a NavigationBar and add an unrelated page in PdfTask_Task_1
        var modified = UpgradeRun.Snapshot(
            TestApp
                .Empty()
                .WithFile(AppPaths.Metadata, first.Text(AppPaths.Metadata))
                .WithFile(AppPaths.Process, first.Text(AppPaths.Process))
                .WithFile($"{DataTaskFolder}/Settings.json", first.Text($"{DataTaskFolder}/Settings.json"))
                .WithFile(
                    $"{DataTaskFolder}/layouts/01_Intro.json",
                    first.Text($"{DataTaskFolder}/layouts/01_Intro.json")
                )
                .WithFile($"{PdfTaskFolder}/Settings.json", first.Text($"{PdfTaskFolder}/Settings.json"))
                .WithFile(
                    $"{PdfTaskFolder}/layouts/pdfReceipt.json",
                    Layout("""{ "id": "nav", "type": "NavigationBar" }""")
                )
                .WithFile($"{PdfTaskFolder}/layouts/01_Intro.json", Layout("""{ "id": "other", "type": "Heading" }"""))
        );

        var second = await UpgradeRun.Of(modified, new PdfServiceTasks());
        Assert.Equal(StepStatus.Completed, second.Step("app.pdfServiceTasks").Status);
        Assert.Empty(second.Step("app.pdfServiceTasks").Findings);
    }

    [Fact]
    public async Task LayoutSetMigrationHeldBack_TaskWithoutCustomPdfLayout_GetsAutomaticPdfTask()
    {
        var app = DataThenFeedbackApp()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"datamodel","tasks":["Task_1"]}]}""")
            .WithFile("App/ui/form/Settings.json", LayoutSettings(pdfLayoutName: null));

        var run = await Migrate(app);
        Assert.Equal(StepStatus.Completed, run.Step("app.pdfServiceTasks").Status);
        var pdfTask =
            ElementById(ProcessOf(run), "PdfTask_Task_1") ?? throw new InvalidOperationException("No pdf task");
        Assert.True(HasAutoPdfTaskIds(pdfTask));
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("null")]
    public async Task EmptyAndNullPdfLayoutName_GetAutomaticPdfTask(string value)
    {
        var app = WithTaskUi(DataThenFeedbackApp(), DataTaskFolder, LayoutSettings(pdfLayoutName: value));
        var run = await Migrate(app);

        Assert.Equal(StepStatus.Completed, run.Step("app.pdfServiceTasks").Status);
        var pdfTask =
            ElementById(ProcessOf(run), "PdfTask_Task_1") ?? throw new InvalidOperationException("No pdf task");
        Assert.True(HasAutoPdfTaskIds(pdfTask));
        Assert.False(run.Has($"{PdfTaskFolder}/Settings.json"));
    }

    [Fact]
    public async Task RetargetedPdf_NoLongerNeedsFollowUpEvenIfExtraFilesRemain()
    {
        var app = WithTaskUi(
            DataThenFeedbackApp(),
            DataTaskFolder,
            LayoutSettings(),
            """{ "id": "nav", "type": "NavigationBar" }"""
        );
        var copied = await Migrate(app);
        Assert.Equal(StepStatus.Manual, copied.Step("app.pdfServiceTasks").Status);

        // Developer retargets pdfReceipt.json properly (removing NavigationBar and pointing summaries at Task_1)
        // even while leaving copied pages behind.
        var fixedLayout = Layout(
            """{ "id": "03PdfReceiptPage", "type": "Summary2", "target": { "type": "page", "id": "03_Behovsbeskrivelse", "taskId": "Task_1" } }"""
        );
        var updated = copied.Result.With(
            AppPath.Parse($"{PdfTaskFolder}/layouts/pdfReceipt.json"),
            new AppFileContent(TextContent.From(fixedLayout))
        );

        var rerun = await UpgradeRun.Of(updated, new PdfServiceTasks());
        Assert.Equal(StepStatus.Completed, rerun.Step("app.pdfServiceTasks").Status);
        Assert.Empty(rerun.Step("app.pdfServiceTasks").Findings);
    }

    [Theory]
    [InlineData("Flow_PdfTask_Task_1_to_Task_2", "DifferentFlow")]
    [InlineData("</altinn:taskExtension>", "<altinn:autoPdfTaskIds /></altinn:taskExtension>")]
    public async Task CopiedPages_WithoutAMatchingCustomServiceTask_NeedNoFollowUp(string before, string after)
    {
        var app = WithTaskUi(
            DataThenFeedbackApp(),
            DataTaskFolder,
            LayoutSettings(),
            """{ "id": "nav", "type": "NavigationBar" }"""
        );
        var copied = await Migrate(app);
        Assert.Equal(StepStatus.Manual, copied.Step("app.pdfServiceTasks").Status);

        var alteredProcess = copied.Text(AppPaths.Process).Replace(before, after, StringComparison.Ordinal);
        var updated = copied.Result.With(
            AppPath.Parse(AppPaths.Process),
            new AppFileContent(TextContent.From(alteredProcess))
        );

        var rerun = await UpgradeRun.Of(updated, new PdfServiceTasks());
        Assert.Equal(StepStatus.Completed, rerun.Step("app.pdfServiceTasks").Status);
        Assert.Empty(rerun.Step("app.pdfServiceTasks").Findings);
    }

    [Fact]
    public async Task TasksWithAndWithoutCustomPdfLayout_EachGetTheirOwnMode()
    {
        var app = WithTaskUi(
                TestApp
                    .Empty()
                    .WithFile(
                        AppPaths.Metadata,
                        Metadata(
                            FormDataType("datamodel", "Task_1", enablePdfCreation: true),
                            FormDataType("second", "Task_2", enablePdfCreation: true)
                        )
                    )
                    .WithFile(
                        AppPaths.Process,
                        Process(
                            StartEvent("StartEvent_1"),
                            Task("Task_1", "data"),
                            Task("Task_2", "data"),
                            EndEvent("EndEvent_1"),
                            Flow("Flow_0", "StartEvent_1", "Task_1"),
                            Flow("Flow_1", "Task_1", "Task_2"),
                            Flow("Flow_2", "Task_2", "EndEvent_1")
                        )
                    ),
                DataTaskFolder,
                LayoutSettings()
            )
            .WithFile(
                "App/ui/Task_2/Settings.json",
                """{ "pages": { "order": ["Page1"] }, "defaultDataType": "second" }"""
            );

        var run = await Migrate(app);
        var process = ProcessOf(run);
        var pdf1 = ElementById(process, "PdfTask_Task_1") ?? throw new InvalidOperationException("No pdf 1");
        var pdf2 = ElementById(process, "PdfTask_Task_2") ?? throw new InvalidOperationException("No pdf 2");
        Assert.False(HasAutoPdfTaskIds(pdf1));
        Assert.True(HasAutoPdfTaskIds(pdf2));
        Assert.True(run.Has($"{PdfTaskFolder}/layouts/pdfReceipt.json"));
        Assert.False(run.Has("App/ui/PdfTask_Task_2/Settings.json"));
    }

    [Fact]
    public async Task EndToEnd_TaskFolders_DataTypeTaskIds_PdfServiceTasks_AndInsertedServiceTaskPolicy()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/SigningModelCreator.cs",
                """
                public class SigningModelCreator
                {
                    public void Create(IInstanceDataMutator mutator) => mutator.AddFormDataElement("signing", new object());
                }
                """
            )
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    FormDataType("model", "Task_1", enablePdfCreation: true),
                    FormDataType("signing", "Task_2", enablePdfCreation: true, autoCreate: false),
                    FormDataType("entry", "Task_3", enablePdfCreation: true, autoCreate: false),
                    FormDataType("notes", "Task_4", enablePdfCreation: true, autoCreate: false)
                )
            )
            .WithFile(
                AppPaths.Process,
                Process(
                    StartEvent("StartEvent_1"),
                    Task("Task_1", "data"),
                    Task("Task_2", "signing", ["sign", "reject"]),
                    Gateway("Gateway_1"),
                    Task("Task_3", "data"),
                    Task("Task_4", "data"),
                    EndEvent("EndEvent_1"),
                    Flow("Flow_start", "StartEvent_1", "Task_1"),
                    Flow("Flow_1", "Task_1", "Task_2"),
                    Flow("Flow_to_gw", "Task_2", "Gateway_1"),
                    ConditionalFlow("Flow_sign", "Gateway_1", "Task_3", """["equals",["gatewayAction"],"sign"]"""),
                    ConditionalFlow("Flow_reject", "Gateway_1", "Task_1", """["equals",["gatewayAction"],"reject"]"""),
                    Flow("Flow_3", "Task_3", "Task_4"),
                    Flow("Flow_4", "Task_4", "EndEvent_1")
                )
            )
            .WithFile(
                AppPaths.LayoutSets,
                """
                {
                  "sets": [
                    { "id": "form", "dataType": "model", "tasks": ["Task_1"] },
                    { "id": "signing", "dataType": "signing", "tasks": ["Task_2"] },
                    { "id": "entries", "dataType": "entry", "type": "subform" },
                    { "id": "notes", "dataType": "notes", "tasks": ["Task_3", "Task_4"] }
                  ]
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile("App/ui/signing/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile("App/ui/entries/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile("App/ui/notes/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile(
                "App/ui/form/layouts/Page1.json",
                """{ "data": { "layout": [{ "id": "entries", "type": "Subform", "layoutSet": "entries" }] } }"""
            )
            .WithFile("App/ui/signing/layouts/Page1.json", """{ "data": { "layout": [] } }""")
            .WithFile("App/ui/entries/layouts/Page1.json", """{ "data": { "layout": [] } }""")
            .WithFile("App/ui/notes/layouts/Page1.json", """{ "data": { "layout": [] } }""")
            .WithFile(
                AppPaths.Policy,
                """
                <?xml version="1.0" encoding="utf-8"?>
                <xacml:Policy PolicyId="policy" Version="1.0" RuleCombiningAlgId="urn:oasis:names:tc:xacml:3.0:rule-combining-algorithm:deny-overrides" xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17">
                  <xacml:Target />
                  <xacml:Rule RuleId="1" Effect="Permit">
                    <xacml:Target>
                      <xacml:AnyOf><xacml:AllOf><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">REGNA</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:rolecode" Category="urn:oasis:names:tc:xacml:1.0:subject-category:access-subject" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match></xacml:AllOf></xacml:AnyOf>
                      <xacml:AnyOf><xacml:AllOf><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">ttd</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:org" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:resource" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">myapp</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:app" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:resource" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">Task_2</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:task" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:resource" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match></xacml:AllOf></xacml:AnyOf>
                      <xacml:AnyOf><xacml:AllOf><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">read</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:oasis:names:tc:xacml:1.0:action:action-id" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:action" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match></xacml:AllOf><xacml:AllOf><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">write</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:oasis:names:tc:xacml:1.0:action:action-id" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:action" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match></xacml:AllOf></xacml:AnyOf>
                    </xacml:Target>
                  </xacml:Rule>
                </xacml:Policy>
                """
            );

        var snapshot = V8App.Upgradable(app);
        var run = await UpgradeRun.Of(snapshot, [.. new V8ToV9Upgrade().Migrations()]);

        var pdfStep = run.Step("app.pdfServiceTasks");
        Assert.Equal(StepStatus.Completed, pdfStep.Status);
        Assert.Equal(
            ["pdf.noCreatedModels", "pdf.signBranch"],
            pdfStep.Findings.Where(f => f.Kind == FindingKind.Info).Select(f => f.Code)
        );

        var flows = ProcessOf(run)
            .Elements()
            .Where(e => e.Name.LocalName == "sequenceFlow")
            .Select(e => $"{e.Attribute("sourceRef")?.Value} -> {e.Attribute("targetRef")?.Value}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "Gateway_1 -> PdfTask_Task_2",
                "Gateway_1 -> Task_1",
                "PdfTask_Task_1 -> Task_2",
                "PdfTask_Task_2 -> Task_3",
                "PdfTask_Task_3 -> Task_4",
                "StartEvent_1 -> Task_1",
                "Task_1 -> PdfTask_Task_1",
                "Task_2 -> Gateway_1",
                "Task_3 -> PdfTask_Task_3",
                "Task_4 -> EndEvent_1",
            ],
            flows
        );

        var policyStep = run.Step("app.insertedServiceTaskPolicy");
        Assert.Contains(policyStep.Findings, f => f.Message.Contains("PdfTask_Task_2", StringComparison.Ordinal));
    }
}
