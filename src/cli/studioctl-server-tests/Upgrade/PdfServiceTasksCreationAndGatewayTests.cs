using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.PdfTaskApp;

namespace Studioctl.Tests.Upgrade;

public sealed class PdfServiceTasksCreationAndGatewayTests
{
    private const string Sign = """["equals",["gatewayAction"],"sign"]""";
    private const string Reject = """["equals",["gatewayAction"],"reject"]""";

    private const string Usings = """
        using System.Threading.Tasks;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Data;
        using Altinn.App.Core.Models;

        """;

    private static readonly Lazy<CSharpProject> _v8Project = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Models
                {
                    public class Instance { }
                    public class DataType { public string Id { get; set; } = ""; }
                }

                namespace Altinn.App.Core.Internal.Data
                {
                    using System.Threading.Tasks;
                    using Altinn.App.Core.Models;

                    public interface IDataClient
                    {
                        Task<object> InsertFormData(Instance instance, string dataTypeId, object dataToSerialize);
                        Task<object> InsertFormData<T>(T dataToSerialize, System.Guid instanceGuid, System.Type type, string org, string app, int instanceOwnerPartyId, string dataType);
                        Task<object> InsertBinaryData(string instanceId, string dataType, string contentType, string filename, System.IO.Stream stream, string generatedFromTask = null);
                    }

                    public interface IDataService
                    {
                        Task<object> InsertJsonObject(object instanceIdentifier, string dataTypeId, object data);
                    }
                }

                namespace Altinn.App.Core.Features
                {
                    using Altinn.App.Core.Models;

                    public interface IInstanceDataMutator
                    {
                        object AddFormDataElement(string dataTypeId, object model);
                        object AddFormDataElement(DataType dataType, object model);
                        object AddBinaryDataElement(string dataTypeId, string contentType, string filename, System.ReadOnlyMemory<byte> bytes);
                    }
                }
                """
            )
        )
    );

    private static TestApp CreationApp() =>
        TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    FormDataType("model", "Task_1", enablePdfCreation: true),
                    FormDataType("signing", "Task_2", enablePdfCreation: true, autoCreate: false)
                )
            )
            .WithFile(
                AppPaths.Process,
                Process(
                    Task("Task_1", "data"),
                    Task("Task_2", "signing"),
                    EndEvent("EndEvent_1"),
                    Flow("Flow_1", "Task_1", "Task_2"),
                    Flow("Flow_2", "Task_2", "EndEvent_1")
                )
            );

    private static TestApp WithSubformLayouts(TestApp app) =>
        app.WithFile(
                "App/ui/Task_1/Settings.json",
                """{ "pages": { "order": ["Page1"] }, "defaultDataType": "model" }"""
            )
            .WithFile(
                "App/ui/Task_1/layouts/Page1.json",
                """{ "data": { "layout": [{ "id": "entries", "type": "Subform", "layoutSet": "signing-entries" }] } }"""
            )
            .WithFile("App/ui/signing-entries/layouts/Page1.json", """{ "data": { "layout": [] } }""");

    private static Task<UpgradeRun> Migrate(TestApp app, bool compiled = false) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8Project.Value), new PdfServiceTasks());

    private static string[] PdfTasks(UpgradeRun run) =>
        [
            .. ProcessOf(run)
                .Elements()
                .Where(e => e.Name.LocalName == "serviceTask")
                .Select(e => e.Attribute("id")?.Value)
                .OfType<string>(),
        ];

    private static string? TargetOf(XElement process, string flowId) =>
        ElementById(process, flowId)?.Attribute("targetRef")?.Value;

    // --- Data element creation tests ---

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task FormSuppliedAtInstantiation_AddsPdfWhenRequired(int minCount, bool expectPdf)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                $$"""
                {
                  "id": "ttd/myapp",
                  "disallowUserInstantiation": true,
                  "dataTypes": [{
                    "id": "report", "taskId": "Task_1", "minCount": {{minCount}}, "maxCount": 1,
                    "enablePdfCreation": true, "appLogic": { "classRef": "Report", "autoCreate": false }
                  }]
                }
                """
            )
            .WithFile(
                AppPaths.Process,
                Process(Task("Task_1", "data"), EndEvent("EndEvent_1"), Flow("Flow_1", "Task_1", "EndEvent_1"))
            );

        var run = await Migrate(app);

        Assert.Equal(expectPdf ? ["PdfTask_Task_1"] : Array.Empty<string>(), PdfTasks(run));
        Assert.Contains("\"autoCreate\": false", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingCreatesTheDataType_NoPdfTask_AndInfo()
    {
        var run = await Migrate(CreationApp());
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(["PdfTask_Task_1"], PdfTasks(run));
        var info = Assert.Single(step.Findings, f => f.Kind == FindingKind.Info);
        Assert.Equal("pdf.noCreatedModels", info.Code);
        Assert.Equal(
            "Skipped PDF service task insertion after task 'Task_2': v8 made its PDF only when the instance had a "
                + "'signing' element, and nothing in the app creates one.",
            info.Message
        );
        Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OneOfTheTasksDataTypesIsCreated_GatewayInfersTheCreatedOne()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    FormDataType("manual", "Task_1", enablePdfCreation: true, autoCreate: false),
                    FormDataType("model", "Task_1", enablePdfCreation: true)
                )
            )
            .WithFile(
                AppPaths.Process,
                Process(
                    Task("Task_1", "data"),
                    Gateway("Gateway_1"),
                    Flow("Flow_1", "Task_1", "Gateway_1"),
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

        var run = await Migrate(app);
        Assert.Equal(["PdfTask_Task_1"], PdfTasks(run));
        Assert.DoesNotContain(run.Findings, f => f.Kind == FindingKind.Info);
        Assert.Contains("<altinn:connectedDataTypeId>model</altinn:connectedDataTypeId>", run.Text(AppPaths.Process));
    }

    [Fact]
    public async Task ShadowFieldsSavedToTheDataType_CreateIt()
    {
        var baseApp = CreationApp();
        var app = baseApp.WithFile(
            AppPaths.Metadata,
            baseApp
                .ReadText(AppPaths.Metadata)
                .Replace(
                    "\"autoCreate\": true,",
                    "\"autoCreate\": true, \"shadowFields\": { \"prefix\": \"SF_\", \"saveToDataType\": \"signing\" },",
                    StringComparison.Ordinal
                )
        );

        var run = await Migrate(app);
        Assert.Equal(["PdfTask_Task_1", "PdfTask_Task_2"], PdfTasks(run));
        Assert.DoesNotContain(run.Findings, f => f.Kind == FindingKind.Info);
    }

    [Theory]
    [InlineData("client.InsertFormData(instance, Signing, new object())")]
    [InlineData("client.InsertFormData(instance, nameof(signing), new object())")]
    [InlineData(
        "client.InsertFormData(new object(), System.Guid.Empty, typeof(object), \"ttd\", \"app\", 1, \"sign\" + \"ing\")"
    )]
    [InlineData("client.InsertBinaryData(\"1/2\", Signing, \"application/xml\", \"signing.xml\", null, \"Task_1\")")]
    [InlineData(
        "client.InsertBinaryData(dataType: Signing, contentType: \"application/xml\", filename: null, stream: null, instanceId: \"1/2\")"
    )]
    [InlineData("service.InsertJsonObject(null, Signing, new object())")]
    [InlineData("mutator.AddFormDataElement(Signing, new object())")]
    [InlineData("mutator.AddBinaryDataElement(Signing, \"application/pdf\", null, default)")]
    public async Task CodeCreatesTheDataTypeWithAConstant_KeepsThePdfTask(string call)
    {
        var app = CreationApp()
            .WithFile(
                "App/logic/Creator.cs",
                Usings
                    + $$"""
                    public class Creator
                    {
                        private const string Signing = "signing";
                        private object signing = new();

                        public object Create(IDataClient client, IDataService service, IInstanceDataMutator mutator, Instance instance) =>
                            {{call}};
                    }
                    """
            );

        var run = await Migrate(app, compiled: true);

        Assert.Equal(StepStatus.Completed, run.Step("app.pdfServiceTasks").Status);
        Assert.Equal(["PdfTask_Task_1", "PdfTask_Task_2"], PdfTasks(run));
        Assert.Empty(run.Step("app.pdfServiceTasks").Findings);
    }

    [Theory]
    [InlineData("client.InsertFormData(instance, dataTypeId, new object())")]
    [InlineData("client.InsertFormData(instance, ReadOnlyId, new object())")]
    [InlineData("mutator.AddFormDataElement(new DataType { Id = \"signing\" }, new object())")]
    public async Task CodeCreatesADataTypeThatIsNotAConstant_KeepsThePdfTask_WithManualFinding(string call)
    {
        var app = CreationApp()
            .WithFile(
                "App/logic/Creator.cs",
                Usings
                    + $$"""
                    public class Creator
                    {
                        private static readonly string ReadOnlyId = "signing";

                        public object Create(IDataClient client, IInstanceDataMutator mutator, Instance instance, string dataTypeId) =>
                            {{call}};
                    }
                    """
            );

        var run = await Migrate(app, compiled: true);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(["PdfTask_Task_1", "PdfTask_Task_2"], PdfTasks(run));
        var finding = Assert.Single(step.Findings, f => f.Code == "pdf.reviewCreation");
        var evidence = Assert.Single(finding.Evidence);
        Assert.Equal(AppPath.Parse("App/logic/Creator.cs"), evidence.Path);
        Assert.Equal(10, evidence.Line);
        Assert.Contains("App/logic/Creator.cs:10", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("client.InsertFormData(instance, \"model\", new object())")]
    [InlineData("new LocalClient().InsertFormData(instance, dataTypeId, new object())")]
    public async Task CodeCreatesOtherElementsOnly_NoPdfTask(string call)
    {
        var app = CreationApp()
            .WithFile(
                "App/logic/Creator.cs",
                Usings
                    + $$"""
                    public class LocalClient
                    {
                        public object InsertFormData(Instance instance, string dataTypeId, object data) => data;
                    }

                    public class Creator
                    {
                        public object Create(IDataClient client, Instance instance, string dataTypeId) => {{call}};
                    }
                    """
            );

        var run = await Migrate(app, compiled: true);

        Assert.Equal(StepStatus.Completed, run.Step("app.pdfServiceTasks").Status);
        Assert.Equal(["PdfTask_Task_1"], PdfTasks(run));
        Assert.Contains(run.Findings, f => f.Code == "pdf.noCreatedModels");
    }

    [Theory]
    [InlineData("client.InsertFormData(instance, dataTypeString: \"signing\", data)", true, false)]
    [InlineData("client.InsertBinaryData(dataType: \"signing\", instanceId: id)", true, false)]
    [InlineData("accessor.AddFormDataElement(\"signing\", data)", true, false)]
    [InlineData("accessor.AddBinaryDataElement(\"signing\", \"application/pdf\", null, bytes)", true, false)]
    [InlineData("service.InsertJsonObject(id, \"signing\", data)", true, false)]
    [InlineData("accessor.AddFormDataElement(Constants.Signing, data)", true, true)]
    [InlineData("client.InsertFormData(instance, \"signing\", data)", true, true)]
    [InlineData("client.InsertBinaryData(id, \"signing\", \"application/pdf\", \"a.pdf\", stream)", true, true)]
    public async Task WithoutASemanticModel_OnlyALiteralInTheDataTypesPositionNamesIt(
        string call,
        bool keepsPdfTask,
        bool requiresManualReview
    )
    {
        var app = CreationApp()
            .WithFile("App/logic/Creator.cs", $$"""public class Creator { public void Create() { {{call}}; } }""");

        var run = await Migrate(app, compiled: false);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(keepsPdfTask ? ["PdfTask_Task_1", "PdfTask_Task_2"] : ["PdfTask_Task_1"], PdfTasks(run));
        Assert.Equal(requiresManualReview ? StepStatus.Manual : StepStatus.Completed, step.Status);
        Assert.Equal(requiresManualReview, step.Findings.Any(f => f.Code == "pdf.reviewCreation"));
    }

    [Fact]
    public async Task SubformInLayoutSetsAndInTaskFolder_CreateTheirDataType()
    {
        var fromLayoutSets = WithSubformLayouts(CreationApp())
            .WithFile(
                AppPaths.LayoutSets,
                """
                {
                  "sets": [
                    { "id": "form", "dataType": "model", "tasks": ["Task_1"] },
                    { "id": "signing-entries", "dataType": "signing", "type": "subform" }
                  ]
                }
                """
            );
        Assert.Equal(["PdfTask_Task_1", "PdfTask_Task_2"], PdfTasks(await Migrate(fromLayoutSets)));

        var fromFolder = WithSubformLayouts(CreationApp())
            .WithFile("App/ui/signing-entries/Settings.json", """{ "defaultDataType": "signing" }""");
        Assert.Equal(["PdfTask_Task_1", "PdfTask_Task_2"], PdfTasks(await Migrate(fromFolder)));

        var otherDataType = WithSubformLayouts(CreationApp())
            .WithFile("App/ui/signing-entries/Settings.json", """{ "defaultDataType": "entries" }""");
        Assert.Equal(["PdfTask_Task_1"], PdfTasks(await Migrate(otherDataType)));
    }

    [Fact]
    public async Task PaymentTaskCreatesItsPaymentDataType_SigningConfigDoesNot()
    {
        var baseApp = CreationApp();
        var paymentApp = baseApp.WithFile(
            AppPaths.Process,
            baseApp
                .ReadText(AppPaths.Process)
                .Replace(
                    "<altinn:taskType>signing</altinn:taskType>",
                    "<altinn:taskType>payment</altinn:taskType><altinn:paymentConfig><altinn:paymentDataType>signing</altinn:paymentDataType></altinn:paymentConfig>",
                    StringComparison.Ordinal
                )
        );
        Assert.Equal(["PdfTask_Task_1", "PdfTask_Task_2"], PdfTasks(await Migrate(paymentApp)));

        var signingConfigApp = baseApp.WithFile(
            AppPaths.Process,
            baseApp
                .ReadText(AppPaths.Process)
                .Replace(
                    "<altinn:taskType>signing</altinn:taskType>",
                    "<altinn:taskType>signing</altinn:taskType><altinn:paymentConfig><altinn:paymentDataType>signing</altinn:paymentDataType></altinn:paymentConfig><altinn:signatureConfig><altinn:signatureDataType>signing</altinn:signatureDataType></altinn:signatureConfig>",
                    StringComparison.Ordinal
                )
        );
        Assert.Equal(["PdfTask_Task_1"], PdfTasks(await Migrate(signingConfigApp)));
    }

    [Fact]
    public async Task AutoCreateInAnyCasing_CreatesIt()
    {
        var baseApp = CreationApp();
        var app = baseApp.WithFile(
            AppPaths.Metadata,
            baseApp
                .ReadText(AppPaths.Metadata)
                .Replace("\"autoCreate\": false,", "\"AutoCreate\": true,", StringComparison.Ordinal)
        );

        Assert.Equal(["PdfTask_Task_1", "PdfTask_Task_2"], PdfTasks(await Migrate(app)));
    }

    [Fact]
    public async Task AnExistingAutoPdfDoesNotProveThatALegacyFlagNeededReview()
    {
        var app = CreationApp()
            .WithFile(
                "App/logic/Creator.cs",
                "class Creator { void Add(string id) => mutator.AddFormDataElement(id, data); }"
            );

        var first = await Migrate(app);
        Assert.Equal(StepStatus.Manual, first.Step("app.pdfServiceTasks").Status);
        Assert.Contains(first.Findings, f => f.Code == "pdf.reviewCreation");
        Assert.DoesNotContain("enablePdfCreation", first.Text(AppPaths.Metadata), StringComparison.Ordinal);

        var second = await UpgradeRun.Of(first.Result, new PdfServiceTasks());
        Assert.Equal(StepStatus.Completed, second.Step("app.pdfServiceTasks").Status);
        Assert.Empty(second.Step("app.pdfServiceTasks").Findings);
    }

    // --- GatewayAction tests ---

    private static TestApp GatewayApp(params string[] elements) =>
        TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    FormDataType("model", "Task_1", enablePdfCreation: false),
                    FormDataType("receipt", "Task_2", enablePdfCreation: true)
                )
            )
            .WithFile(AppPaths.Process, Process(elements));

    private static string[] GatewayElements(
        string taskType = "signing",
        string signCondition = Sign,
        string rejectCondition = Reject,
        string gateway = """    <bpmn:exclusiveGateway id="Gateway_1" />"""
    ) =>
        [
            Task("Task_1", "data"),
            Task("Task_2", taskType),
            gateway,
            EndEvent("EndEvent_1"),
            Flow("Flow_1", "Task_1", "Task_2"),
            Flow("Flow_to_gw", "Task_2", "Gateway_1"),
            ConditionalFlow("Flow_sign", "Gateway_1", "EndEvent_1", signCondition),
            ConditionalFlow("Flow_reject", "Gateway_1", "Task_1", rejectCondition),
        ];

    private static string WithDiagram(string process, params string[] diagramElements) =>
        process.Replace(
            "</bpmn:definitions>",
            "  <bpmndi:BPMNDiagram id=\"BPMNDiagram_1\">\n"
                + "    <bpmndi:BPMNPlane id=\"BPMNPlane_1\" bpmnElement=\"Process_1\">\n"
                + string.Join("\n", diagramElements)
                + "\n    </bpmndi:BPMNPlane>\n  </bpmndi:BPMNDiagram>\n</bpmn:definitions>",
            StringComparison.Ordinal
        );

    private static string Shape(string id, int x, int y, int width, int height) =>
        $"      <bpmndi:BPMNShape id=\"{id}_di\" bpmnElement=\"{id}\"><dc:Bounds x=\"{x}\" y=\"{y}\" width=\"{width}\" height=\"{height}\" /></bpmndi:BPMNShape>";

    private static string Edge(string id, int x1, int y1, int x2, int y2) =>
        $"      <bpmndi:BPMNEdge id=\"{id}_di\" bpmnElement=\"{id}\"><di:waypoint x=\"{x1}\" y=\"{y1}\" /><di:waypoint x=\"{x2}\" y=\"{y2}\" /></bpmndi:BPMNEdge>";

    [Fact]
    public async Task SigningTaskWithSignAndRejectGateway_GetsThePdfTaskOnTheSignBranch()
    {
        var run = await Migrate(GatewayApp(GatewayElements()));
        var step = run.Step("app.pdfServiceTasks");
        var process = ProcessOf(run);

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal("Gateway_1", TargetOf(process, "Flow_to_gw"));
        Assert.Equal("PdfTask_Task_2", TargetOf(process, "Flow_sign"));
        Assert.Equal("EndEvent_1", TargetOf(process, "Flow_PdfTask_Task_2_to_EndEvent_1"));
        Assert.Equal(
            "PdfTask_Task_2",
            ElementById(process, "Flow_PdfTask_Task_2_to_EndEvent_1")?.Attribute("sourceRef")?.Value
        );
        Assert.Equal("Task_1", TargetOf(process, "Flow_reject"));
        var pdfTask = ElementById(process, "PdfTask_Task_2") ?? throw new InvalidOperationException("No pdf task");
        Assert.Equal("Task_2", pdfTask.Descendants().Single(e => e.Name.LocalName == "taskId").Value);
        var info = Assert.Single(step.Findings, f => f.Kind == FindingKind.Info);
        Assert.Equal("pdf.signBranch", info.Code);
        Assert.DoesNotContain("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignBranchFlowIdCollision_SkipsTheTask_AndReportsNoPlacement()
    {
        var run = await Migrate(
            GatewayApp([.. GatewayElements(), Flow("Flow_PdfTask_Task_2_to_EndEvent_1", "Task_1", "EndEvent_1")])
        );

        Assert.Equal("EndEvent_1", TargetOf(ProcessOf(run), "Flow_sign"));
        Assert.Contains(run.Findings, f => f.Code == "pdf.flowIdCollision");
        Assert.DoesNotContain(run.Findings, f => f.Kind == FindingKind.Info);
    }

    [Fact]
    public async Task SignAndRejectConditions_AreComparedAsJson()
    {
        var run = await Migrate(
            GatewayApp(
                GatewayElements(
                    signCondition: "\n  [ \"equals\", [ \"gatewayAction\" ],\n    \"sign\" ]\n",
                    rejectCondition: "[\"equals\", [\"gatewayAction\"], \"reject\"]"
                )
            )
        );

        Assert.Equal(StepStatus.Completed, run.Step("app.pdfServiceTasks").Status);
        Assert.Equal("PdfTask_Task_2", TargetOf(ProcessOf(run), "Flow_sign"));
    }

    public static TheoryData<string, string[]> OtherGatewayShapes =>
        new()
        {
            { "data task", GatewayElements(taskType: "data") },
            { "two sign flows", GatewayElements(rejectCondition: Sign) },
            {
                "conditions that are not JSON",
                GatewayElements(signCondition: "gatewayAction == 'sign'", rejectCondition: "gatewayAction == 'reject'")
            },
            { "other actions", GatewayElements(signCondition: """["equals",["gatewayAction"],"confirm"]""") },
            {
                "condition beyond the action",
                GatewayElements(signCondition: """["and",["equals",["gatewayAction"],"sign"],["dataModel","ok"]]""")
            },
            {
                "default flow",
                GatewayElements(gateway: """    <bpmn:exclusiveGateway id="Gateway_1" default="Flow_reject" />""")
            },
            {
                "third flow",
                [
                    .. GatewayElements(),
                    ConditionalFlow("Flow_other", "Gateway_1", "EndEvent_2", """["equals",["dataModel","x"],true]"""),
                    EndEvent("EndEvent_2"),
                ]
            },
            {
                "second incoming flow",
                [.. GatewayElements(), StartEvent("StartEvent_1"), Flow("Flow_start", "StartEvent_1", "Gateway_1")]
            },
            {
                "gateway between",
                [
                    .. GatewayElements()
                        .Select(e =>
                            e.Replace(
                                "id=\"Flow_to_gw\" sourceRef=\"Task_2\"",
                                "id=\"Flow_to_gw\" sourceRef=\"Gateway_0\"",
                                StringComparison.Ordinal
                            )
                        ),
                    Gateway("Gateway_0"),
                    Flow("Flow_to_gw0", "Task_2", "Gateway_0"),
                ]
            },
            {
                "another gatewayAction gateway on the sign branch",
                [
                    .. GatewayElements()
                        .Select(e =>
                            e.Replace("targetRef=\"EndEvent_1\">", "targetRef=\"Gateway_2\">", StringComparison.Ordinal)
                        ),
                    Gateway("Gateway_2"),
                    ConditionalFlow(
                        "Flow_confirm",
                        "Gateway_2",
                        "EndEvent_1",
                        """["equals",["gatewayAction"],"confirm"]"""
                    ),
                ]
            },
        };

    [Theory]
    [MemberData(nameof(OtherGatewayShapes))]
    public async Task OtherGatewayActionShapes_GetNoPdfTask_AndAWarning(string shape, string[] elements)
    {
        var app = GatewayApp(elements);
        var processBefore = app.ReadText(AppPaths.Process);

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.True(processBefore == run.Text(AppPaths.Process), shape);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Contains(step.Findings, f => f.Code == "pdf.chooseGatewayBranch");
        Assert.Contains(step.Findings, f => f.Code == "pdf.insertTasks");
        Assert.Contains("enablePdfCreation", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TaskWithCustomPdfLayoutBeforeGatewayAction_WarningAsksForItsLayoutSet()
    {
        var app = GatewayApp(GatewayElements(taskType: "data"))
            .WithFile(
                "App/ui/Task_2/Settings.json",
                """{ "pages": { "order": ["page1"], "pdfLayoutName": "pdf" }, "defaultDataType": "receipt" }"""
            )
            .WithFile("App/ui/Task_2/layouts/page1.json", """{ "data": { "layout": [] } }""")
            .WithFile(
                "App/ui/Task_2/layouts/pdf.json",
                """{ "data": { "layout": [{ "id": "pdf-instance", "type": "InstanceInformation" }] } }"""
            );

        var run = await Migrate(app);
        var warning = Assert.Single(run.Findings, f => f.Code == "pdf.chooseGatewayBranch");
        Assert.Contains("not autoPdfTaskIds", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignBranch_GetsAShapeBelowTheGateway_AndEdgesForItsFlows()
    {
        var bpmn = WithDiagram(
            Process(GatewayElements()),
            Shape("Task_1", 150, 80, 100, 80),
            Shape("Task_2", 300, 80, 100, 80),
            Shape("Gateway_1", 455, 95, 50, 50),
            Shape("EndEvent_1", 560, 102, 36, 36),
            Edge("Flow_1", 250, 120, 300, 120),
            Edge("Flow_to_gw", 400, 120, 455, 120),
            Edge("Flow_sign", 505, 120, 560, 120),
            Edge("Flow_reject", 480, 95, 200, 80)
        );
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    FormDataType("model", "Task_1", enablePdfCreation: false),
                    FormDataType("receipt", "Task_2", enablePdfCreation: true)
                )
            )
            .WithFile(AppPaths.Process, bpmn);
        var before = XDocument.Parse(bpmn);

        var run = await Migrate(app);
        var plane = XDocument
            .Parse(run.Text(AppPaths.Process))
            .Descendants()
            .Single(e => e.Name.LocalName == "BPMNPlane");
        var bounds = ElementById(plane, "PdfTask_Task_2_di")?.Elements().Single();
        Assert.Equal(["430", "205", "100", "80"], Attributes(bounds, "x", "y", "width", "height"));
        Assert.Equal(["480", "145", "480", "205"], Waypoints(plane, "Flow_sign_di"));
        Assert.Equal(["530", "245", "560", "120"], Waypoints(plane, "Flow_PdfTask_Task_2_to_EndEvent_1_di"));
        var planeBefore = before.Descendants().Single(e => e.Name.LocalName == "BPMNPlane");
        Assert.Equal(Waypoints(planeBefore, "Flow_reject_di"), Waypoints(plane, "Flow_reject_di"));
        Assert.Equal(Waypoints(planeBefore, "Flow_to_gw_di"), Waypoints(plane, "Flow_to_gw_di"));
        Assert.Contains(run.Findings, f => f.Code == "pdf.reviewDiagram");
    }

    [Fact]
    public async Task GatewayWithoutAShape_StillGetsThePdfTask_AndAWarningAboutTheDiagram()
    {
        var bpmn = WithDiagram(
            Process(GatewayElements()),
            Shape("Task_1", 150, 80, 100, 80),
            Shape("Task_2", 300, 80, 100, 80),
            Shape("EndEvent_1", 560, 102, 36, 36),
            Edge("Flow_1", 250, 120, 300, 120)
        );
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                Metadata(
                    FormDataType("model", "Task_1", enablePdfCreation: false),
                    FormDataType("receipt", "Task_2", enablePdfCreation: true)
                )
            )
            .WithFile(AppPaths.Process, bpmn);

        var run = await Migrate(app);
        var step = run.Step("app.pdfServiceTasks");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal("PdfTask_Task_2", TargetOf(ProcessOf(run), "Flow_sign"));
        Assert.DoesNotContain("PdfTask_Task_2_di", run.Text(AppPaths.Process), StringComparison.Ordinal);
        Assert.Contains(
            step.Findings,
            f => f.Code == "pdf.missingShape" && f.Message.Contains("gateway 'Gateway_1'", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(step.Findings, f => f.Code == "pdf.reviewDiagram");
    }

    [Fact]
    public async Task PdfTaskAddedAsTheTodoSays_IsMigratedOnTheNextRun()
    {
        var first = await Migrate(GatewayApp(GatewayElements(taskType: "data")));
        Assert.Equal(StepStatus.Manual, first.Step("app.pdfServiceTasks").Status);

        var updatedProcess = Process([
            .. GatewayElements(taskType: "data")
                .Select(e =>
                    e.Replace("targetRef=\"EndEvent_1\">", "targetRef=\"PdfTask_Task_2\">", StringComparison.Ordinal)
                ),
            PdfServiceTask("PdfTask_Task_2", autoPdfTaskId: "Task_2"),
            Flow("Flow_pdf", "PdfTask_Task_2", "EndEvent_1"),
        ]);
        var manualSnapshot = first.Result.With(
            AppPath.Parse(AppPaths.Process),
            new AppFileContent(TextContent.From(updatedProcess))
        );

        var second = await UpgradeRun.Of(manualSnapshot, new PdfServiceTasks());
        Assert.Equal(StepStatus.Completed, second.Step("app.pdfServiceTasks").Status);
        Assert.Equal(updatedProcess, second.Text(AppPaths.Process));
        Assert.DoesNotContain("enablePdfCreation", second.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondRun_TreatsThePdfTaskOnTheSignBranchAsMigrated()
    {
        var first = await Migrate(GatewayApp(GatewayElements()));
        var processAfterFirst = first.Text(AppPaths.Process);

        // Re-introduce the flag as after a partial run where another task kept the flag.
        var withFlagAgain = first.Result.With(
            AppPath.Parse(AppPaths.Metadata),
            new AppFileContent(
                TextContent.From(
                    Metadata(
                        FormDataType("model", "Task_1", enablePdfCreation: false),
                        FormDataType("receipt", "Task_2", enablePdfCreation: true)
                    )
                )
            )
        );
        var second = await UpgradeRun.Of(withFlagAgain, new PdfServiceTasks());

        Assert.Equal(StepStatus.Completed, second.Step("app.pdfServiceTasks").Status);
        Assert.Equal(processAfterFirst, second.Text(AppPaths.Process));
        Assert.Contains(second.Findings, f => f.Code == "pdf.alreadyPresent");
    }

    private static string[] Attributes(XElement? element, params string[] names) =>
        [.. names.Select(name => element?.Attribute(name)?.Value ?? "")];

    private static string[] Waypoints(XElement plane, string edgeId) =>
        [
            .. ElementById(plane, edgeId)
                ?.Elements()
                .Where(e => e.Name.LocalName == "waypoint")
                .SelectMany(waypoint => Attributes(waypoint, "x", "y"))
                ?? [],
        ];
}
