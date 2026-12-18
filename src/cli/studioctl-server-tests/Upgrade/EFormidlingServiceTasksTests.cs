using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.PdfTaskApp;

namespace Studioctl.Tests.Upgrade;

public sealed class EFormidlingServiceTasksTests
{
    private const string Id = "app.eFormidlingServiceTasks";
    private const string Metadata = AppPaths.Metadata;
    private const string ProcessPath = AppPaths.Process;
    private const string Settings = "App/appsettings.json";
    private const string Program = "App/Program.cs";

    private const string BpmnNamespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\"";

    private static readonly string[] _fullConfig =
    [
        "    \"receiver\": \"910075918\"",
        "    \"sendAfterTaskId\": \"Task_1\"",
        "    \"process\": \"urn:no:difi:profile:arkivmelding:administrasjon:ver1.0\"",
        "    \"standard\": \"urn:no:difi:arkivmelding:xsd::arkivmelding\"",
        "    \"typeVersion\": \"2.0\"",
        "    \"type\": \"arkivmelding\"",
        "    \"securityLevel\": 3",
        "    \"dataTypes\": [\"model\"]",
    ];

    private static string MetadataWithEFormidling(params string[] properties) =>
        """
            {
              "id": "ttd/myapp",
              "org": "ttd",
              "eFormidling": {
            """
        + "\n"
        + string.Join(",\n", properties)
        + "\n"
        + """
              },
              "dataTypes": []
            }
            """;

    private static string Process(params string[] elements) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<bpmn:definitions {BpmnNamespaces}>\n  <bpmn:process id=\"Process_1\">\n"
        + string.Concat(elements.Select(e => "    " + e + "\n"))
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    private static string StartEvent(string id) => $"<bpmn:startEvent id=\"{id}\" />";

    private static string EndEvent(string id) => $"<bpmn:endEvent id=\"{id}\" />";

    private static string Task(string id, string taskType) =>
        $"<bpmn:task id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{taskType}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:task>";

    private static string ServiceTask(string id, string taskType, string config = "") =>
        $"<bpmn:serviceTask id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{taskType}</altinn:taskType>{config}</altinn:taskExtension></bpmn:extensionElements></bpmn:serviceTask>";

    private static string Gateway(string id) => $"<bpmn:exclusiveGateway id=\"{id}\" />";

    private static string Flow(string id, string source, string target) =>
        $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\" />";

    private static string ConditionalFlow(string id, string source, string target, string condition) =>
        $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\"><bpmn:conditionExpression>{condition}</bpmn:conditionExpression></bpmn:sequenceFlow>";

    private static string LinearProcess() =>
        Process(
            StartEvent("StartEvent_1"),
            Task("Task_1", "data"),
            EndEvent("EndEvent_1"),
            Flow("Flow_start", "StartEvent_1", "Task_1"),
            Flow("Flow_end", "Task_1", "EndEvent_1")
        );

    private static string GateJson(bool enabled) =>
        $$"""
            {
              "AppSettings": {
                "EnableEFormidling": {{(enabled ? "true" : "false")}}
              }
            }
            """;

    private static XElement RequireById(XElement process, string id)
    {
        var element = ElementById(process, id);
        Assert.NotNull(element);
        return element;
    }

    private static XElement EFormidlingConfig(XElement serviceTask) =>
        serviceTask.Descendants().Single(e => e.Name.LocalName == "eFormidlingConfig");

    private static TestApp AppWithGatewayAfterTask1(params string[] formDataTypes)
    {
        var dataTypes = string.Join(
            ",\n",
            formDataTypes.Select(id =>
                $$"""
                        {
                          "id": "{{id}}",
                          "taskIds": ["Task_1"],
                          "appLogic": { "classRef": "Altinn.App.Models.{{id}}" }
                        }
                    """
            )
        );
        return TestApp
            .Empty()
            .WithFile(
                Metadata,
                $$"""
                {
                  "id": "ttd/myapp",
                  "eFormidling": {
                {{string.Join(",\n", _fullConfig)}}
                  },
                  "dataTypes": [
                {{dataTypes}}
                  ]
                }
                """
            )
            .WithFile(
                ProcessPath,
                Process(
                    Task("Task_1", "data"),
                    Gateway("Gateway_1"),
                    EndEvent("EndEvent_1"),
                    EndEvent("EndEvent_2"),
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
                    )
                )
            );
    }

    private static string? PinnedDataType(UpgradeRun run) =>
        RequireById(ProcessOf(run), "Gateway_1")
            .Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "connectedDataTypeId")
            ?.Value;

    // UpgradeRun also checks that a second run changes nothing.
    [Fact]
    public async Task LegacyConfig_WithGateOnEverywhere_GetsServiceTaskOffInDevelopmentAndBlockStripped()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile(Program, "services.AddEFormidlingServices2<Metadata, Receiver>();");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());
        var process = ProcessOf(run);

        var task = ElementById(process, "EFormidlingTask_Task_1");
        Assert.NotNull(task);
        Assert.Equal("serviceTask", task.Name.LocalName);
        Assert.Equal("Send med eFormidling", task.Attribute("name")?.Value);
        Assert.Equal("eFormidling", task.Descendants().Single(e => e.Name.LocalName == "taskType").Value);
        Assert.Equal("EFormidlingTask_Task_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);

        var config = EFormidlingConfig(task);
        Assert.Equal("910075918", config.Elements().Single(e => e.Name.LocalName == "receiver").Value);
        Assert.Equal("arkivmelding", config.Elements().Single(e => e.Name.LocalName == "type").Value);
        Assert.Equal("3", config.Elements().Single(e => e.Name.LocalName == "securityLevel").Value);
        Assert.Equal("model", config.Descendants().Single(e => e.Name.LocalName == "dataType").Value);
        Assert.Equal<string?>(["development"], DisabledEnvironments(config));

        Assert.DoesNotContain("eFormidling", run.Text(Metadata), StringComparison.Ordinal);
        Assert.DoesNotContain("EnableEFormidling", run.Text(Settings), StringComparison.Ordinal);
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("eformidling.disabledForDevelopment", finding.Code);
        Assert.Equal(FindingKind.Changed, finding.Kind);
        Assert.Contains("<altinn:disabled env=\"development\">", finding.Message, StringComparison.Ordinal);
        Assert.Equal(
            new Evidence(AppPath.Parse(ProcessPath), 0, "EFormidlingTask_Task_1"),
            Assert.Single(finding.Evidence)
        );
    }

    [Fact]
    public async Task GateOffInDevelopment_TaskIsOffInDevelopmentWithoutTheDevelopmentFinding()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile("App/appsettings.Development.json", GateJson(enabled: false))
            .WithFile(Program, "services.AddEFormidling();");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        var config = EFormidlingConfig(RequireById(ProcessOf(run), "EFormidlingTask_Task_1"));
        Assert.Equal<string?>(["development"], DisabledEnvironments(config));
        var gate = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("eformidling.disabledEnvironments", gate.Code);
        Assert.Contains("[development]", gate.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GateOnOnlyInDevelopment_TaskIsOffEverywhereAndNeedsNoRegistration()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, GateJson(enabled: false))
            .WithFile("App/appsettings.Development.json", GateJson(enabled: true));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        var config = EFormidlingConfig(RequireById(ProcessOf(run), "EFormidlingTask_Task_1"));
        Assert.Equal<string?>(["development", "staging", "production"], DisabledEnvironments(config));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            ["eformidling.disabledEnvironments", "eformidling.disabledForDevelopment"],
            step.Findings.Select(f => f.Code)
        );
        Assert.Contains("[staging, production]", step.Findings[0].Message, StringComparison.Ordinal);
    }

    private static IEnumerable<string?> DisabledEnvironments(XElement config) =>
        config.Elements().Where(e => e.Name.LocalName == "disabled").Select(e => e.Attribute("env")?.Value);

    [Fact]
    public async Task EnabledGateWithoutRegistrationRequiresManualWorkButStillInsertsTask()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, GateJson(enabled: true));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.NotNull(ElementById(ProcessOf(run), "EFormidlingTask_Task_1"));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var missing = Assert.Single(run.Step(Id).Findings, f => f.Kind == FindingKind.Manual);
        Assert.Equal("eformidling.missingRegistration", missing.Code);
        Assert.Contains("stops at startup", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GateDisabledEverywhere_TaskIsDisabled_NoManualAction()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess());

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());
        var config = EFormidlingConfig(RequireById(ProcessOf(run), "EFormidlingTask_Task_1"));

        var disabled = Assert.Single(config.Elements(), e => e.Name.LocalName == "disabled");
        Assert.Null(disabled.Attribute("env"));
        Assert.Equal("true", disabled.Value);
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var warning = Assert.Single(step.Findings, f => f.Code == "eformidling.disabled");
        Assert.Equal(FindingKind.Warning, warning.Kind);
        Assert.Contains("not enabled in any appsettings", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GateDiffersPerEnvironment_EmitsPerEnvironmentDisabled()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile("App/appsettings.Production.json", GateJson(enabled: false));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());
        var config = EFormidlingConfig(RequireById(ProcessOf(run), "EFormidlingTask_Task_1"));

        Assert.Equal<string?>(["development", "production"], DisabledEnvironments(config));
        Assert.All(config.Elements().Where(e => e.Name.LocalName == "disabled"), e => Assert.Equal("true", e.Value));

        Assert.Contains(run.Step(Id).Findings, f => f.Code == "eformidling.disabledForDevelopment");
        var gate = Assert.Single(run.Step(Id).Findings, f => f.Code == "eformidling.disabledEnvironments");
        Assert.Equal(FindingKind.Warning, gate.Kind);
        Assert.Contains("differed per environment", gate.Message, StringComparison.Ordinal);
        Assert.Contains("[production]", gate.Message, StringComparison.Ordinal);
        Assert.Equal(
            new Evidence(AppPath.Parse(ProcessPath), 0, "EFormidlingTask_Task_1"),
            Assert.Single(gate.Evidence)
        );
    }

    [Fact]
    public async Task LegacyPdfTaskForSameTask_EFormidlingIsInsertedAfterIt()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(
                ProcessPath,
                Process(
                    StartEvent("StartEvent_1"),
                    Task("Task_1", "data"),
                    ServiceTask("PdfTask_Task_1", "pdf"),
                    EndEvent("EndEvent_1"),
                    Flow("Flow_start", "StartEvent_1", "Task_1"),
                    Flow("Flow_pdf", "Task_1", "PdfTask_Task_1"),
                    Flow("Flow_end", "PdfTask_Task_1", "EndEvent_1")
                )
            )
            .WithFile(Settings, GateJson(enabled: true));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());
        var process = ProcessOf(run);

        Assert.NotNull(ElementById(process, "EFormidlingTask_Task_1"));
        Assert.Equal("EFormidlingTask_Task_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        Assert.Equal(
            "EndEvent_1",
            ElementById(process, "Flow_EFormidlingTask_Task_1_to_EndEvent_1")?.Attribute("targetRef")?.Value
        );
    }

    [Fact]
    public async Task LegacyPdfTaskOnTheSignBranch_EFormidlingFollowsItAndPreservesItsModel()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(
                ProcessPath,
                Process(
                    Task("Task_1", "signing"),
                    Gateway("Gateway_1"),
                    ServiceTask("PdfTask_Task_1", "pdf"),
                    Gateway("AfterPdf"),
                    EndEvent("EndEvent_1"),
                    StartEvent("StartEvent_1"),
                    Flow("Flow_start", "StartEvent_1", "Task_1"),
                    Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                    ConditionalFlow(
                        "Flow_sign",
                        "Gateway_1",
                        "PdfTask_Task_1",
                        """["equals",["gatewayAction"],"sign"]"""
                    ),
                    ConditionalFlow(
                        "Flow_reject",
                        "Gateway_1",
                        "StartEvent_1",
                        """["equals",["gatewayAction"],"reject"]"""
                    ),
                    Flow("Flow_end", "PdfTask_Task_1", "AfterPdf"),
                    ConditionalFlow("Check", "AfterPdf", "EndEvent_1", """["dataModel","done"]""")
                )
            )
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile("App/ui/Task_1/Settings.json", """{"defaultDataType":"original"}""")
            .WithFile("App/ui/PdfTask_Task_1/Settings.json", """{"defaultDataType":"receipt"}""");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());
        var process = ProcessOf(run);

        Assert.Equal("Gateway_1", ElementById(process, "Flow_to_gw")?.Attribute("targetRef")?.Value);
        Assert.Equal("PdfTask_Task_1", ElementById(process, "Flow_sign")?.Attribute("targetRef")?.Value);
        Assert.Equal("StartEvent_1", ElementById(process, "Flow_reject")?.Attribute("targetRef")?.Value);
        Assert.Equal("EFormidlingTask_Task_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        Assert.Equal(
            "AfterPdf",
            ElementById(process, "Flow_EFormidlingTask_Task_1_to_AfterPdf")?.Attribute("targetRef")?.Value
        );
        var gateway = RequireById(process, "AfterPdf");
        Assert.Equal("receipt", gateway.Descendants().Single(e => e.Name.LocalName == "connectedDataTypeId").Value);
    }

    [Fact]
    public async Task PdfTaskBehindASharedGateway_EFormidlingDoesNotFollowIt()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(
                ProcessPath,
                Process(
                    Task("Task_1", "signing"),
                    Task("Task_2", "signing"),
                    Gateway("Gateway_1"),
                    ServiceTask("PdfTask_Task_1", "pdf"),
                    EndEvent("EndEvent_1"),
                    StartEvent("StartEvent_1"),
                    Flow("Flow_start", "StartEvent_1", "Task_1"),
                    Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                    Flow("Flow_2_to_gw", "Task_2", "Gateway_1"),
                    ConditionalFlow(
                        "Flow_sign",
                        "Gateway_1",
                        "PdfTask_Task_1",
                        """["equals",["gatewayAction"],"sign"]"""
                    ),
                    ConditionalFlow(
                        "Flow_reject",
                        "Gateway_1",
                        "StartEvent_1",
                        """["equals",["gatewayAction"],"reject"]"""
                    ),
                    Flow("Flow_end", "PdfTask_Task_1", "EndEvent_1")
                )
            )
            .WithFile(Settings, GateJson(enabled: true));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());
        var process = ProcessOf(run);

        Assert.Equal("EndEvent_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        Assert.Equal("PdfTask_Task_1", ElementById(process, "Flow_sign")?.Attribute("targetRef")?.Value);
        Assert.Null(ElementById(process, "Flow_EFormidlingTask_Task_1_to_EndEvent_1"));
    }

    [Fact]
    public async Task DuplicateBlocksDoNotMigrateOneAndRemoveTheOther()
    {
        const string source = """{"eFormidling":{"receiver":"A"},"eFormidling":{}}""";
        var app = TestApp.Empty().WithFile(Metadata, source);

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal("metadata.duplicateEFormidling", Assert.Single(run.Step(Id).Findings).Code);
        Assert.Equal(source, run.Text(Metadata));
    }

    [Fact]
    public async Task EmptyBlock_IsStripped_NoTask_NoManualAction()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Metadata,
                """
                {
                  "id": "ttd/myapp",
                  "eFormidling": {},
                  "dataTypes": []
                }
                """
            )
            .WithFile(ProcessPath, LinearProcess());

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.DoesNotContain("eFormidling", run.Text(Metadata), StringComparison.Ordinal);
        Assert.Null(ElementById(ProcessOf(run), "EFormidlingTask_Task_1"));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var warning = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("eformidling.emptyBlock", FindingKind.Warning), (warning.Code, warning.Kind));
    }

    [Theory]
    [InlineData("""{"eFormidling": {}, "dataTypes": []}""")]
    [InlineData("""{"id": "ttd/test", "eFormidling": null}""")]
    public async Task InlineEmptyOrNullBlock_IsStrippedCleanly(string source)
    {
        var app = TestApp.Empty().WithFile(Metadata, source);

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.DoesNotContain("eFormidling", run.Text(Metadata), StringComparison.Ordinal);
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal("eformidling.emptyBlock", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task UnknownOnlyBlock_WarnsAboutUnknownFieldsAndRemovesBlock()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Metadata,
                """
                {
                  "id": "ttd/myapp",
                  "eFormidling": { "receivers": ["910075918"] },
                  "dataTypes": []
                }
                """
            );

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.DoesNotContain("eFormidling", run.Text(Metadata), StringComparison.Ordinal);
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(
            [
                ("eformidling.unknownMetadataFields", FindingKind.Warning),
                ("eformidling.emptyBlock", FindingKind.Warning),
            ],
            run.Step(Id).Findings.Select(f => (f.Code, f.Kind))
        );
    }

    [Fact]
    public async Task NoSendAfterTaskId_LeavesBlock_RequiresManualAction()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Metadata,
                MetadataWithEFormidling("    \"receiver\": \"910075918\"", "    \"type\": \"arkivmelding\"")
            )
            .WithFile(ProcessPath, LinearProcess());

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Null(ElementById(ProcessOf(run), "EFormidlingTask_Task_1"));
        Assert.Contains("eFormidling", run.Text(Metadata), StringComparison.Ordinal);
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("eformidling.missingSourceTaskId", FindingKind.Manual), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task AnchorTaskMissingFromProcess_IsSkipped_BlockKept_ManualAction()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Metadata,
                MetadataWithEFormidling("    \"sendAfterTaskId\": \"Task_Ghost\"", "    \"receiver\": \"910075918\"")
            )
            .WithFile(ProcessPath, LinearProcess());

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Contains("eFormidling", run.Text(Metadata), StringComparison.Ordinal);
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal(
            ["eformidling.missingSourceTask", "eformidling.insertTask"],
            run.Step(Id).Findings.Select(f => f.Code)
        );
        var manual = Assert.Single(run.Step(Id).Findings, f => f.Kind == FindingKind.Manual);
        Assert.Contains(new Evidence(AppPath.Parse(Metadata), 0, "eFormidling.sendAfterTaskId"), manual.Evidence);
        Assert.Contains(new Evidence(AppPath.Parse(ProcessPath), 0, ""), manual.Evidence);
    }

    [Fact]
    public async Task InlineMetadataAndInlineGate_AreStrippedCleanly()
    {
        var metadata = MetadataWithEFormidling(_fullConfig)
            .Replace("\n  \"eFormidling\"", " \"eFormidling\"", StringComparison.Ordinal);
        const string gate = """{"AppSettings":{"EnableEFormidling":true, "Other": 17}}""";
        var app = TestApp
            .Empty()
            .WithFile(Metadata, metadata)
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, gate)
            .WithFile(Program, "services.AddEFormidling();");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal("eformidling.disabledForDevelopment", Assert.Single(run.Step(Id).Findings).Code);
        Assert.DoesNotContain("eFormidling", run.Text(Metadata), StringComparison.Ordinal);
        Assert.DoesNotContain("EnableEFormidling", run.Text(Settings), StringComparison.Ordinal);
        Assert.Contains("\"Other\": 17", run.Text(Settings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GateCleanup_OnlyTouchesTheFlagInTheAppSettingsSection()
    {
        const string settings = """
            {
              "Other": {
                "EnableEFormidling": true
              },
              "Example": "EnableEFormidling",
              "AppSettings": {
                "Nested": {"EnableEFormidling":true},
                "EnableEFormidling": false
              }
            }
            """;
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, settings);

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        var expected = settings.Replace(",\n    \"EnableEFormidling\": false", "", StringComparison.Ordinal);
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(expected, run.Text(Settings));
    }

    [Fact]
    public async Task GateWithTrailingComment_IsStrippedAndCommentStays()
    {
        const string settings = "{\n  \"AppSettings\": {\n    \"EnableEFormidling\": true // keep this comment\n  }\n}";
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, settings)
            .WithFile(Program, "services.AddEFormidling();");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.DoesNotContain("EnableEFormidling", run.Text(Settings), StringComparison.Ordinal);
        Assert.Contains("// keep this comment", run.Text(Settings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"UNKNOWN\"")]
    [InlineData("42")]
    public async Task InvalidGateValue_WarnsTreatsAsUnsetAndRemovesObsoleteSetting(string value)
    {
        var settings = "{\n  \"AppSettings\": {\n    \"EnableEFormidling\": " + value + "\n  }\n}";
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, settings);

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.DoesNotContain("EnableEFormidling", run.Text(Settings), StringComparison.Ordinal);
        Assert.Contains(run.Step(Id).Findings, f => f.Code == "eformidling.invalidGate");
        Assert.Contains(run.Step(Id).Findings, f => f.Code == "eformidling.disabled");
    }

    [Fact]
    public async Task AbsentLegacyBlock_DoesNotRetireAStandaloneWholeLineGate()
    {
        var gate = GateJson(enabled: false);
        var app = TestApp.Empty().WithFile(Metadata, """{"dataTypes":[]}""").WithFile(Settings, gate);

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(gate, run.Text(Settings));
    }

    [Fact]
    public async Task ConflictingAliases_KeepBothSourcesAndEnableTheEnvironment()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile("App/appsettings.TT02.json", GateJson(enabled: true))
            .WithFile("App/appsettings.Staging.json", GateJson(enabled: false));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        var conflict = Assert.Single(run.Step(Id).Findings, f => f.Code == "eformidling.conflictingEnvironment");
        Assert.Contains("'staging'", conflict.Message, StringComparison.Ordinal);
        Assert.Equal(
            ["App/appsettings.Staging.json", "App/appsettings.TT02.json"],
            conflict.Evidence.Select(e => e.Path.Value).Order(StringComparer.Ordinal)
        );
        var gate = Assert.Single(run.Step(Id).Findings, f => f.Code == "eformidling.disabledEnvironments");
        Assert.Contains("[development, production]", gate.Message, StringComparison.Ordinal);
        var disabled = EFormidlingConfig(RequireById(ProcessOf(run), "EFormidlingTask_Task_1"))
            .Elements()
            .Where(e => e.Name.LocalName == "disabled")
            .Select(e => e.Attribute("env")?.Value);
        Assert.Equal<string?>(["development", "production"], disabled);
    }

    [Fact]
    public async Task ServiceId_IsDroppedWithWarning()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling([.. _fullConfig, "    \"serviceId\": \"DPO\""]))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, GateJson(enabled: true));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());
        var config = EFormidlingConfig(RequireById(ProcessOf(run), "EFormidlingTask_Task_1"));

        Assert.DoesNotContain(config.Elements(), e => e.Name.LocalName == "serviceId");
        Assert.Contains(run.Step(Id).Findings, f => f.Code == "eformidling.droppedServiceId");
    }

    [Theory]
    [InlineData("data")]
    [InlineData("eFormidling")]
    public async Task UnrelatedTaskWithExpectedId_LeavesLegacySettingsIntact(string taskType)
    {
        var metadata = MetadataWithEFormidling(_fullConfig);
        var process = Process(
            Task("Task_1", "data"),
            Task("EFormidlingTask_Task_1", taskType),
            EndEvent("EndEvent_1"),
            Flow("Flow_mid", "Task_1", "EFormidlingTask_Task_1"),
            Flow("Flow_end", "EFormidlingTask_Task_1", "EndEvent_1")
        );
        var app = TestApp
            .Empty()
            .WithFile(Metadata, metadata)
            .WithFile(ProcessPath, process)
            .WithFile(Settings, GateJson(enabled: true));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal(metadata, run.Text(Metadata));
        Assert.Contains("EnableEFormidling", run.Text(Settings), StringComparison.Ordinal);
        Assert.Equal(process, run.Text(ProcessPath));
    }

    [Fact]
    public async Task MissingRequiredValues_RequiresManualWorkButStillInsertsTask()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Metadata,
                MetadataWithEFormidling("    \"sendAfterTaskId\": \"Task_1\"", "    \"receiver\": \"910075918\"")
            )
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile(Program, "services.AddEFormidling();");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.NotNull(ElementById(ProcessOf(run), "EFormidlingTask_Task_1"));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var missing = Assert.Single(run.Step(Id).Findings, f => f.Kind == FindingKind.Manual);
        Assert.Equal("eformidling.missingRequiredFields", missing.Code);
        Assert.Contains("stops at startup", missing.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                "eFormidling.process",
                "eFormidling.standard",
                "eFormidling.typeVersion",
                "eFormidling.type",
                "eFormidling.securityLevel",
            ],
            missing.Evidence.Select(e => e.Symbol)
        );
    }

    [Fact]
    public async Task NoEFormidlingBlock_IsNoOp()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Metadata,
                """
                {
                  "id": "ttd/myapp",
                  "dataTypes": []
                }
                """
            )
            .WithFile(ProcessPath, LinearProcess());

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Empty(run.Step(Id).Findings);
        Assert.Null(ElementById(ProcessOf(run), "EFormidlingTask_Task_1"));
    }

    [Theory]
    [InlineData("""{ "defaultDataType": "second" }""", null)]
    [InlineData("""{ "DefaultDataType": "second" }""", null)]
    [InlineData(null, """{ "sets": [{ "id": "form", "dataType": "second", "tasks": ["Task_1"] }] }""")]
    [InlineData(
        """{ "defaultDataType": "first" }""",
        """{ "sets": [{ "id": "form", "dataType": "second", "tasks": ["Task_1"] }] }"""
    )]
    [InlineData("{}", """{ "sets": [{ "id": "form", "dataType": "second", "tasks": ["Task_1"] }] }""")]
    [InlineData(
        """{ "defaultDataType": " " }""",
        """{ "sets": [{ "id": "form", "dataType": "second", "tasks": ["Task_1"] }] }"""
    )]
    public async Task Gateway_IsPinnedToTheDataModelOfTheTasksUiSettings(string? taskFolderSettings, string? layoutSets)
    {
        var app = AppWithGatewayAfterTask1("first", "second");
        if (taskFolderSettings is not null)
            app = app.WithFile("App/ui/Task_1/Settings.json", taskFolderSettings);
        if (layoutSets is not null)
            app = app.WithFile(AppPaths.LayoutSets, layoutSets);

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal("second", PinnedDataType(run));
        var warning = Assert.Single(run.Step(Id).Findings, f => f.Code == "eformidling.pinnedGatewayModel");
        Assert.Contains("now has <altinn:connectedDataTypeId>second", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("App/ui/Task_1/Settings.json")]
    [InlineData("App/ui/layout-sets.json")]
    public async Task UnreadableUiSettingsFile_BlocksMigrationAndReportsPath(string file)
    {
        var app = AppWithGatewayAfterTask1("first", "second").WithFile(file, "{ not json");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        var unreadable = Assert.Single(run.Step("app.read").Findings, f => f.Code == "file.unreadable");
        Assert.Equal(file, Assert.Single(unreadable.Evidence).Path.Value);
    }

    [Theory]
    [InlineData("{}", "second")]
    [InlineData("""{"defaultDataType":"first","DefaultDataType":"second"}""", null)]
    public async Task SharedGateways_UseTheOtherTasksModelOnlyWhenTheSourceModelIsAbsent(
        string settings,
        string? expected
    )
    {
        const string path = "App/ui/Task_1/Settings.json";
        var app = AppWithGatewayAfterTask1("first", "second")
            .WithFile(
                ProcessPath,
                Process(
                    Task("Task_1", "data"),
                    Task("Task_2", "data"),
                    Gateway("Gateway_1"),
                    Gateway("Gateway_2"),
                    EndEvent("End"),
                    Flow("F1", "Task_1", "Gateway_1"),
                    Flow("F2", "Task_2", "Gateway_1"),
                    ConditionalFlow("F3", "Gateway_1", "Gateway_2", """["dataModel","a"]"""),
                    ConditionalFlow("F4", "Gateway_2", "End", """["dataModel","b"]""")
                )
            )
            .WithFile(path, settings)
            .WithFile("App/ui/Task_2/Settings.json", """{"defaultDataType":"second"}""");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        var process = ProcessOf(run);
        foreach (var gateway in new[] { "Gateway_1", "Gateway_2" })
        {
            var binding = RequireById(process, gateway)
                .Descendants()
                .SingleOrDefault(e => e.Name.LocalName == "connectedDataTypeId");
            Assert.Equal(expected, binding?.Value);
        }

        var findings = run.Step(Id).Findings;
        if (expected is null)
        {
            var warning = Assert.Single(findings, f => f.Code == "process.unreadableModelSettings");
            Assert.Equal(path, Assert.Single(warning.Evidence).Path.Value);
            Assert.Contains(findings, f => f.Code == "eformidling.unknownGatewayModel");
        }
        else
        {
            Assert.Contains(
                findings,
                f =>
                    f.Code == "eformidling.pinnedGatewayModel"
                    && f.Message.Contains("no UI model for [Task_1]", StringComparison.Ordinal)
            );
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"sets":[{"id":"form","tasks":["Task_1"]}]}""")]
    public async Task Gateway_WithNoDataModelInTheTasksUiSettings_IsLeftToTheDeveloper(string? layoutSets)
    {
        var app = AppWithGatewayAfterTask1("first", "second");
        if (layoutSets is not null)
            app = app.WithFile(AppPaths.LayoutSets, layoutSets)
                .WithFile("App/ui/Task_1/Settings.json", """{"defaultDataType":"first"}""");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Null(PinnedDataType(run));
        var warning = Assert.Single(run.Step(Id).Findings, f => f.Code == "eformidling.unknownGatewayModel");
        Assert.Contains("can fail", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LowercaseGateAndJsonComments_AreStrippedCleanly()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, LinearProcess())
            .WithFile(
                Settings,
                """
                {
                  // Legacy gate
                  "appSettings": {
                    "enableEFormidling": true,
                    "Other": 1,
                  }
                }
                """
            )
            .WithFile(Program, "services.AddEFormidling();");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var updated = run.Text(Settings);
        Assert.DoesNotContain("enableEFormidling", updated, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("// Legacy gate", updated, StringComparison.Ordinal);
        Assert.Contains("\"Other\": 1", updated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingMetadata_WarnsAndSkips()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("eformidling.missingMetadata", FindingKind.Warning), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task MissingProcess_LeavesMetadataAndRequiresManualAction()
    {
        var metadata = MetadataWithEFormidling(_fullConfig);
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Metadata, metadata), new EFormidlingServiceTasks());

        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal(metadata, run.Text(Metadata));
        Assert.Equal("eformidling.missingProcess", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task ReportsUnmappedEnvironmentExistingTasksUnknownFieldsAndMissingRegistration()
    {
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling([.. _fullConfig, "    \"customExtra\": \"val\""]))
            .WithFile(
                ProcessPath,
                Process(
                    StartEvent("StartEvent_1"),
                    Task("Task_1", "data"),
                    ServiceTask("ExistingSend", "eFormidling"),
                    EndEvent("EndEvent_1"),
                    Flow("Flow_start", "StartEvent_1", "Task_1"),
                    Flow("Flow_mid", "Task_1", "ExistingSend"),
                    Flow("Flow_end", "ExistingSend", "EndEvent_1")
                )
            )
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile("App/appsettings.CustomEnv.json", GateJson(enabled: false));

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        var codes = run.Step(Id).Findings.Select(f => f.Code).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("eformidling.unknownMetadataFields", codes);
        Assert.Contains("eformidling.existingTasks", codes);
        Assert.Contains("eformidling.unmappedEnvironment", codes);
        Assert.Contains("eformidling.missingRegistration", codes);
    }

    [Fact]
    public async Task UpdatesBpmnDiagramWhenPresent()
    {
        const string processWithDiagram = """
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI">
              <bpmn:process id="Process_1">
                <bpmn:task id="Task_1">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:endEvent id="EndEvent_1" />
                <bpmn:sequenceFlow id="Flow_end" sourceRef="Task_1" targetRef="EndEvent_1" />
              </bpmn:process>
              <bpmndi:BPMNDiagram id="Diagram_1">
                <bpmndi:BPMNPlane id="Plane_1" bpmnElement="Process_1">
                  <bpmndi:BPMNShape id="Task_1_di" bpmnElement="Task_1">
                    <dc:Bounds x="100" y="100" width="100" height="80" />
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNShape id="EndEvent_1_di" bpmnElement="EndEvent_1">
                    <dc:Bounds x="300" y="120" width="36" height="36" />
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNEdge id="Flow_end_di" bpmnElement="Flow_end">
                    <di:waypoint x="200" y="140" />
                    <di:waypoint x="300" y="138" />
                  </bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn:definitions>
            """;

        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(ProcessPath, processWithDiagram)
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile(Program, "services.AddEFormidling();");

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks());

        Assert.Contains("EFormidlingTask_Task_1_di", run.Text(ProcessPath), StringComparison.Ordinal);
        Assert.Contains(
            "Flow_EFormidlingTask_Task_1_to_EndEvent_1_di",
            run.Text(ProcessPath),
            StringComparison.Ordinal
        );
        Assert.Single(run.Step(Id).Findings, f => f.Code == "eformidling.reviewDiagram");
    }

    [Fact]
    public async Task InsertedServiceTaskPolicyAndFeedbackTasksRunAfterEFormidlingServiceTasks()
    {
        const string policy = """
            <?xml version="1.0" encoding="utf-8"?>
            <xacml:Policy PolicyId="1" Version="1.0" RuleCombiningAlgId="urn:oasis:names:tc:xacml:3.0:rule-combining-algorithm:deny-overrides" xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17">
              <xacml:Target />
              <xacml:Rule RuleId="r1" Effect="Permit">
                <xacml:Target>
                  <xacml:AnyOf><xacml:AllOf><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">DAGL</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:rolecode" Category="urn:oasis:names:tc:xacml:1.0:subject-category:access-subject" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match></xacml:AllOf></xacml:AnyOf>
                  <xacml:AnyOf><xacml:AllOf>
                    <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">ttd</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:org" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:resource" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match>
                    <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">myapp</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:app" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:resource" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match>
                    <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">Task_1</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:altinn:task" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:resource" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match>
                  </xacml:AllOf></xacml:AnyOf>
                  <xacml:AnyOf><xacml:AllOf><xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal"><xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">read</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="urn:oasis:names:tc:xacml:1.0:action:action-id" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:action" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false" /></xacml:Match></xacml:AllOf></xacml:AnyOf>
                </xacml:Target>
              </xacml:Rule>
            </xacml:Policy>
            """;
        var app = TestApp
            .Empty()
            .WithFile(Metadata, MetadataWithEFormidling(_fullConfig))
            .WithFile(
                ProcessPath,
                Process(
                    StartEvent("StartEvent_1"),
                    Task("Task_1", "data"),
                    Task("Task_2", "feedback"),
                    EndEvent("EndEvent_1"),
                    Flow("Flow_start", "StartEvent_1", "Task_1"),
                    Flow("Flow_mid", "Task_1", "Task_2"),
                    Flow("Flow_end", "Task_2", "EndEvent_1")
                )
            )
            .WithFile(AppPaths.Policy, policy)
            .WithFile(Settings, GateJson(enabled: true))
            .WithFile(Program, "services.AddEFormidling();");

        var run = await UpgradeRun.Of(
            app,
            new EFormidlingServiceTasks(),
            new InsertedServiceTaskPolicy(),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Contains("EFormidlingTask_Task_1", run.Text(AppPaths.Policy), StringComparison.Ordinal);
        Assert.Equal("policy.addedTaskGrants", Assert.Single(run.Step("app.insertedServiceTaskPolicy").Findings).Code);
        Assert.Equal(
            "process.removeReceiptWait",
            Assert.Single(run.Step("app.feedbackTasksBehindServiceTasks").Findings).Code
        );
    }
}
