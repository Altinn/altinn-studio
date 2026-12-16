using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.EFormidlingServiceTaskMigration;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class EFormidlingServiceTaskMigratorTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<MigrationResult> MigrateResult() =>
        await TempAppFolder.ApplyAsync(new EFormidlingServiceTaskMigrator(_app.App).Plan());

    private async Task<IReadOnlyList<string>> Migrate() => (await MigrateResult()).Warnings;

    private XElement ProcessAfter()
    {
        var doc = XDocument.Parse(_app.Read("config/process/process.bpmn"));
        var root = doc.Root ?? throw new InvalidOperationException("process.bpmn has no root element");
        return root.Elements().Single(e => e.Name.LocalName == "process");
    }

    private static XElement? ElementById(XElement process, string id) =>
        process.Elements().FirstOrDefault(e => e.Attribute("id")?.Value == id);

    private static XElement RequireById(XElement process, string id)
    {
        var element = ElementById(process, id);
        Assert.NotNull(element);
        return element;
    }

    private static XElement EFormidlingConfig(XElement serviceTask) =>
        serviceTask.Descendants().Single(e => e.Name.LocalName == "eFormidlingConfig");

    /// <summary>A linear StartEvent → Task_1 → EndEvent_1 process (Task_1 is the sendAfterTaskId anchor).</summary>
    private static string LinearProcess() =>
        Process(
            StartEvent("StartEvent_1"),
            Task("Task_1", "data"),
            EndEvent("EndEvent_1"),
            Flow("Flow_start", "StartEvent_1", "Task_1"),
            Flow("Flow_end", "Task_1", "EndEvent_1")
        );

    /// <summary>applicationmetadata.json with a legacy eFormidling block; pass properties as raw JSON lines.</summary>
    private static string MetadataWithEFormidling(params string[] eFormidlingProperties) =>
        """
            {
              "id": "ttd/myapp",
              "org": "ttd",
              "eFormidling": {
            """
        + "\n"
        + string.Join(",\n", eFormidlingProperties)
        + "\n"
        + """
              },
              "dataTypes": []
            }
            """;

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

    private void WriteEnableEFormidling(bool enabled, string? environment = null) =>
        _app.Write(
            environment is null ? "appsettings.json" : $"appsettings.{environment}.json",
            $$"""
            {
              "AppSettings": {
                "EnableEFormidling": {{(enabled ? "true" : "false")}}
              }
            }
            """
        );

    /// <summary>
    /// An app whose eFormidling block sends after Task_1, which a gateway with conditions follows, and whose
    /// applicationmetadata.json binds the form data types <paramref name="formDataTypes"/> to Task_1, in that order.
    /// </summary>
    private void WriteAppWithGatewayAfterTask1(params string[] formDataTypes)
    {
        _app.Write(
            "config/applicationmetadata.json",
            $$"""
            {
              "id": "ttd/myapp",
              "eFormidling": {
            {{string.Join(",\n", _fullConfig)}}
              },
              "dataTypes": [
            {{string.Join(",\n", formDataTypes.Select(id => FormDataType(id, "Task_1", enablePdfCreation: false)))}}
              ]
            }
            """
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                Gateway("Gateway_1"),
                EndEvent("EndEvent_1"),
                EndEvent("EndEvent_2"),
                Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                ConditionalFlow("Flow_yes", "Gateway_1", "EndEvent_1", "[\"equals\", [\"dataModel\", \"done\"], true]"),
                ConditionalFlow("Flow_no", "Gateway_1", "EndEvent_2", "[\"equals\", [\"dataModel\", \"done\"], false]")
            )
        );
    }

    private string? PinnedDataType() =>
        RequireById(ProcessAfter(), "Gateway_1")
            .Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "connectedDataTypeId")
            ?.Value;

    private static string GatewayWarning(IReadOnlyList<string> warnings) =>
        Assert.Single(warnings, w => w.StartsWith("Gateway 'Gateway_1'", StringComparison.Ordinal));

    [Fact]
    public async Task LegacyConfig_WithGateEnabled_GetsServiceTaskAndBlockStripped()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        WriteEnableEFormidling(enabled: true);
        // A registration keeps the advisory warning quiet so a clean migration reports no follow-up.
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");

        var result = await MigrateResult();
        var process = ProcessAfter();

        // Task_1 --Flow_end--> EFormidlingTask_Task_1 --newFlow--> EndEvent_1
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
        // Gate enabled everywhere -> no <disabled> element.
        Assert.DoesNotContain(config.Elements(), e => e.Name.LocalName == "disabled");

        Assert.DoesNotContain("eFormidling", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.DoesNotContain("EnableEFormidling", _app.Read("appsettings.json"), StringComparison.Ordinal);
        Assert.Empty(result.Todos);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task EnabledGateWithoutRegistration_IsATodo()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        WriteEnableEFormidling(enabled: true);

        var result = await MigrateResult();

        Assert.NotNull(ElementById(ProcessAfter(), "EFormidlingTask_Task_1"));
        var missing = Assert.Single(result.Findings, item => item.RequiresManualWork);
        Assert.Equal("eformidling.missingRegistration", missing.Code);
        Assert.Contains("stops at startup", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GateDisabledEverywhere_TaskIsDisabled_NoManualAction()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        // No appsettings enabling the flag -> the gate defaults to disabled everywhere.

        var result = await MigrateResult();
        var config = EFormidlingConfig(RequireById(ProcessAfter(), "EFormidlingTask_Task_1"));

        var disabled = config.Elements().Single(e => e.Name.LocalName == "disabled");
        Assert.Null(disabled.Attribute("env"));
        Assert.Equal("true", disabled.Value);
        Assert.Contains(result.Warnings, w => w.Contains("not enabled in any appsettings", StringComparison.Ordinal));
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task GateDiffersPerEnvironment_EmitsPerEnvironmentDisabled()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        WriteEnableEFormidling(enabled: true); // base: enabled
        WriteEnableEFormidling(enabled: false, environment: "Production"); // production: disabled

        var result = await MigrateResult();
        var config = EFormidlingConfig(RequireById(ProcessAfter(), "EFormidlingTask_Task_1"));

        var disabled = config.Elements().Where(e => e.Name.LocalName == "disabled").ToList();
        Assert.Single(disabled);
        Assert.Equal("production", disabled[0].Attribute("env")?.Value);
        Assert.Equal("true", disabled[0].Value);
        var gate = Assert.Single(result.Findings, item => item.Code == "eformidling.disabledEnvironments");
        Assert.Equal(UpgradeFindingKind.Warning, gate.Kind);
        Assert.Contains("differed per environment", gate.Message, StringComparison.Ordinal);
        Assert.Contains("[production]", gate.Message, StringComparison.Ordinal);
        Assert.Equal(
            new UpgradeEvidence("App/config/process/process.bpmn", 0, "EFormidlingTask_Task_1"),
            Assert.Single(gate.Evidence)
        );
    }

    [Fact]
    public async Task LegacyPdfTaskForSameTask_EFormidlingIsInsertedAfterIt()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        // Job 8 has already run: Task_1 --> PdfTask_Task_1 --> EndEvent_1. The shipment went out after
        // the PDF in v8, so the eFormidling task must land after the PDF task.
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("StartEvent_1"),
                Task("Task_1", "data"),
                PdfServiceTask("PdfTask_Task_1"),
                EndEvent("EndEvent_1"),
                Flow("Flow_start", "StartEvent_1", "Task_1"),
                Flow("Flow_pdf", "Task_1", "PdfTask_Task_1"),
                Flow("Flow_end", "PdfTask_Task_1", "EndEvent_1")
            )
        );
        WriteEnableEFormidling(enabled: true);

        await Migrate();
        var process = ProcessAfter();

        // PdfTask_Task_1 --Flow_end--> EFormidlingTask_Task_1 --newFlow--> EndEvent_1
        Assert.NotNull(ElementById(process, "EFormidlingTask_Task_1"));
        Assert.Equal("EFormidlingTask_Task_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        var newFlow = ElementById(process, "Flow_EFormidlingTask_Task_1_to_EndEvent_1");
        Assert.Equal("EndEvent_1", newFlow?.Attribute("targetRef")?.Value);
    }

    [Fact]
    public async Task LegacyPdfTaskOnTheSignBranch_EFormidlingFollowsIt()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        // Job 8 put the signing task's PDF task on the sign branch of the gateway after it. In v8 the shipment went
        // out after the PDF, and only on sign, since reject abandons the task; and nothing but the gateway may follow
        // the signing task, or the gateway loses the signer's action.
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "signing"),
                Gateway("Gateway_1"),
                PdfServiceTask("PdfTask_Task_1"),
                EndEvent("EndEvent_1"),
                StartEvent("StartEvent_1"),
                Flow("Flow_start", "StartEvent_1", "Task_1"),
                Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                ConditionalFlow("Flow_sign", "Gateway_1", "PdfTask_Task_1", """["equals",["gatewayAction"],"sign"]"""),
                ConditionalFlow(
                    "Flow_reject",
                    "Gateway_1",
                    "StartEvent_1",
                    """["equals",["gatewayAction"],"reject"]"""
                ),
                Flow("Flow_end", "PdfTask_Task_1", "EndEvent_1")
            )
        );
        WriteEnableEFormidling(enabled: true);

        await Migrate();
        var process = ProcessAfter();

        Assert.Equal("Gateway_1", ElementById(process, "Flow_to_gw")?.Attribute("targetRef")?.Value);
        Assert.Equal("PdfTask_Task_1", ElementById(process, "Flow_sign")?.Attribute("targetRef")?.Value);
        Assert.Equal("StartEvent_1", ElementById(process, "Flow_reject")?.Attribute("targetRef")?.Value);
        Assert.Equal("EFormidlingTask_Task_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        Assert.Equal(
            "EndEvent_1",
            ElementById(process, "Flow_EFormidlingTask_Task_1_to_EndEvent_1")?.Attribute("targetRef")?.Value
        );
    }

    [Fact]
    public async Task PdfTaskBehindASharedGateway_EFormidlingDoesNotFollowIt()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        // Task_2 enters Gateway_1 too, so the PDF migration would not have put Task_1's PDF task on its sign branch,
        // and a shipment behind it would also go out after Task_2.
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "signing"),
                Task("Task_2", "signing"),
                Gateway("Gateway_1"),
                PdfServiceTask("PdfTask_Task_1"),
                EndEvent("EndEvent_1"),
                StartEvent("StartEvent_1"),
                Flow("Flow_start", "StartEvent_1", "Task_1"),
                Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                Flow("Flow_2_to_gw", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_sign", "Gateway_1", "PdfTask_Task_1", """["equals",["gatewayAction"],"sign"]"""),
                ConditionalFlow(
                    "Flow_reject",
                    "Gateway_1",
                    "StartEvent_1",
                    """["equals",["gatewayAction"],"reject"]"""
                ),
                Flow("Flow_end", "PdfTask_Task_1", "EndEvent_1")
            )
        );
        WriteEnableEFormidling(enabled: true);

        await Migrate();
        var process = ProcessAfter();

        Assert.Equal("EndEvent_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        Assert.Equal("PdfTask_Task_1", ElementById(process, "Flow_sign")?.Attribute("targetRef")?.Value);
        Assert.Null(ElementById(process, "Flow_EFormidlingTask_Task_1_to_EndEvent_1"));
    }

    [Fact]
    public async Task DuplicateBlocksDoNotMigrateOneAndRemoveTheOther()
    {
        const string file = "config/applicationmetadata.json";
        const string source = """{"eFormidling":{"receiver":"A"},"eFormidling":{}}""";
        _app.Write(file, source);
        var result = await MigrateResult();
        Assert.True(result.RequiresManualFollowUp);
        Assert.Equal("metadata.duplicateEFormidling", Assert.Single(result.Findings).Code);
        Assert.Equal(source, _app.Read(file));
    }

    [Fact]
    public async Task EmptyBlock_IsStripped_NoTask_NoManualAction()
    {
        _app.Write(
            "config/applicationmetadata.json",
            """
            {
              "id": "ttd/myapp",
              "eFormidling": {},
              "dataTypes": []
            }
            """
        );
        _app.Write("config/process/process.bpmn", LinearProcess());

        var result = await MigrateResult();

        Assert.DoesNotContain("eFormidling", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Null(ElementById(ProcessAfter(), "EFormidlingTask_Task_1"));
        Assert.Contains(result.Warnings, w => w.Contains("empty legacy eFormidling block", StringComparison.Ordinal));
        Assert.Empty(result.Todos);
    }

    [Theory]
    [InlineData("""{"eFormidling": {}, "dataTypes": []}""")]
    [InlineData("""{"id": "ttd/test", "eFormidling": null}""")]
    public async Task InlineEmptyBlock_ReportsOnlyTheUnfinishedRemoval(string source)
    {
        const string file = "config/applicationmetadata.json";
        _app.Write(file, source);

        var result = await MigrateResult();

        Assert.Equal(source, _app.Read(file));
        Assert.Equal(
            ["eformidling.retainedMetadataBlock", "eformidling.finishCleanup"],
            result.Findings.Select(item => item.Code)
        );
        Assert.True(result.RequiresManualFollowUp);
    }

    [Fact]
    public async Task NoSendAfterTaskId_LeavesBlock_RequiresManualAction()
    {
        _app.Write(
            "config/applicationmetadata.json",
            MetadataWithEFormidling("    \"receiver\": \"910075918\"", "    \"type\": \"arkivmelding\"")
        );
        _app.Write("config/process/process.bpmn", LinearProcess());

        var result = await MigrateResult();

        Assert.Null(ElementById(ProcessAfter(), "EFormidlingTask_Task_1"));
        Assert.Contains("eFormidling", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(result.Todos, t => t.Contains("no sendAfterTaskId", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnchorTaskMissingFromProcess_IsSkipped_BlockKept_ManualAction()
    {
        _app.Write(
            "config/applicationmetadata.json",
            MetadataWithEFormidling("    \"sendAfterTaskId\": \"Task_Ghost\"", "    \"receiver\": \"910075918\"")
        );
        _app.Write("config/process/process.bpmn", LinearProcess());

        var result = await MigrateResult();

        Assert.Contains("eFormidling", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(result.Warnings, w => w.Contains("Task_Ghost", StringComparison.Ordinal));
        Assert.NotEmpty(result.Todos);
        Assert.Equal(
            ["eformidling.missingSourceTask", "eformidling.insertTask"],
            result.Findings.Select(item => item.Code)
        );
        var action = Assert.Single(result.Findings, item => item.RequiresManualWork);
        Assert.Contains(
            new UpgradeEvidence("App/config/applicationmetadata.json", 0, "eFormidling.sendAfterTaskId"),
            action.Evidence
        );
        Assert.Contains(new UpgradeEvidence("App/config/process/process.bpmn", 0, ""), action.Evidence);
    }

    [Fact]
    public async Task RetainedSettings_IdentifyBothFilesForManualCleanup()
    {
        var metadata = MetadataWithEFormidling(_fullConfig)
            .Replace("\n  \"eFormidling\"", " \"eFormidling\"", StringComparison.Ordinal);
        const string gate = """{"AppSettings":{"EnableEFormidling":true}}""";
        _app.Write("config/applicationmetadata.json", metadata);
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        _app.Write("appsettings.json", gate);

        var result = await MigrateResult();

        Assert.Equal(metadata, _app.Read("config/applicationmetadata.json"));
        Assert.Equal(gate, _app.Read("appsettings.json"));
        var cleanup = Assert.Single(result.Findings, item => item.RequiresManualWork);
        Assert.Equal("eformidling.finishCleanup", cleanup.Code);
        Assert.Equal(
            [
                new UpgradeEvidence("App/config/applicationmetadata.json", 3, "eFormidling"),
                new UpgradeEvidence("App/appsettings.json", 1, "AppSettings:EnableEFormidling"),
            ],
            cleanup.Evidence
        );
        Assert.Contains(result.Findings, item => item.Code == "eformidling.retainedMetadataBlock");
        Assert.Contains(result.Findings, item => item.Code == "eformidling.retainedGate");
        Assert.Single(result.Todos);
    }

    [Fact]
    public async Task RetainedInlineGate_StillNeedsCleanupAfterTheMetadataWasRemoved()
    {
        const string settings = "appsettings.Staging.json";
        const string gate = """
            {
              "AppSettings": {"EnableEFormidling": true, "Other": 17}
            }
            """;
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        _app.Write(settings, gate);

        var original = await MigrateResult();
        var task = _app.Read("config/process/process.bpmn");
        Assert.DoesNotContain("eFormidling", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);

        var repeat = await MigrateResult();

        Assert.Equal(task, _app.Read("config/process/process.bpmn"));
        Assert.Equal(gate, _app.Read(settings));
        Assert.Equal(
            ["eformidling.retainedGate", "eformidling.finishCleanup"],
            repeat.Findings.Select(item => item.Code)
        );
        foreach (var run in new[] { original, repeat })
        {
            var action = Assert.Single(run.Findings, item => item.RequiresManualWork);
            Assert.Equal("eformidling.finishCleanup", action.Code);
            Assert.Equal(
                new UpgradeEvidence("App/appsettings.Staging.json", 2, "AppSettings:EnableEFormidling"),
                Assert.Single(action.Evidence)
            );
        }

        _app.Write(settings, """{"AppSettings":{"Other":17}}""");
        Assert.Empty((await MigrateResult()).Findings);
    }

    [Fact]
    public async Task RetainedMetadata_PreservesTheGateUntilARetryCanVerifyTheInstalledTask()
    {
        const string file = "config/applicationmetadata.json";
        var removable = MetadataWithEFormidling(_fullConfig);
        var inline = removable.Replace("\n  \"eFormidling\"", " \"eFormidling\"", StringComparison.Ordinal);
        _app.Write(file, inline);
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        WriteEnableEFormidling(enabled: true);
        var gate = _app.Read("appsettings.json");

        var first = await MigrateResult();
        var task = _app.Read("config/process/process.bpmn");
        var repeat = await MigrateResult();

        Assert.Equal(gate, _app.Read("appsettings.json"));
        Assert.Equal(inline, _app.Read(file));
        Assert.Equal(task, _app.Read("config/process/process.bpmn"));
        foreach (var run in new[] { first, repeat })
        {
            var action = Assert.Single(run.Findings, item => item.RequiresManualWork);
            Assert.Equal("eformidling.finishCleanup", action.Code);
            Assert.Equal("eFormidling", Assert.Single(action.Evidence).Symbol);
        }

        _app.Write(file, removable);
        var resumed = await MigrateResult();

        Assert.False(resumed.RequiresManualFollowUp);
        Assert.Equal(task, _app.Read("config/process/process.bpmn"));
        Assert.DoesNotContain("eFormidling", _app.Read(file), StringComparison.Ordinal);
        Assert.DoesNotContain("EnableEFormidling", _app.Read("appsettings.json"), StringComparison.Ordinal);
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
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("appsettings.json", settings);

        var result = await MigrateResult();

        var expected = settings.Replace(",\n    \"EnableEFormidling\": false", "", StringComparison.Ordinal);
        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(expected, _app.Read("appsettings.json"));
        Assert.Empty((await MigrateResult()).Findings);
        Assert.Equal(expected, _app.Read("appsettings.json"));
    }

    [Theory]
    [InlineData("true // keep this comment")]
    [InlineData("\"UNKNOWN\"")]
    [InlineData("42")]
    public async Task UnexpectedGateSyntax_IsPreservedAndStillReportedOnRetry(string value)
    {
        var settings = "{\n  \"AppSettings\": {\n    \"EnableEFormidling\": " + value + "\n  }\n}";
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        _app.Write("appsettings.json", settings);

        var first = await MigrateResult();
        var repeat = await MigrateResult();

        Assert.Equal(settings, _app.Read("appsettings.json"));
        foreach (var run in new[] { first, repeat })
        {
            var gate = Assert.Single(run.Findings, item => item.Code == "eformidling.retainedGate");
            Assert.Equal(3, Assert.Single(gate.Evidence).Line);
            Assert.Equal(
                "eformidling.finishCleanup",
                Assert.Single(run.Findings, item => item.RequiresManualWork).Code
            );
        }
    }

    [Fact]
    public async Task AbsentLegacyBlock_DoesNotRetireAStandaloneWholeLineGate()
    {
        _app.Write("config/applicationmetadata.json", """{"dataTypes":[]}""");
        WriteEnableEFormidling(enabled: false);
        var settings = _app.Read("appsettings.json");
        var result = await MigrateResult();
        Assert.Empty(result.Findings);
        Assert.Equal(settings, _app.Read("appsettings.json"));
    }

    [Fact]
    public async Task ConflictingAliases_KeepBothSourcesAndEnableTheEnvironment()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        WriteEnableEFormidling(enabled: true, environment: "TT02");
        WriteEnableEFormidling(enabled: false, environment: "Staging");

        var result = await MigrateResult();

        var conflict = Assert.Single(result.Findings, item => item.Code == "eformidling.conflictingEnvironment");
        Assert.Contains("'staging'", conflict.Message, StringComparison.Ordinal);
        Assert.Equal(
            ["App/appsettings.Staging.json", "App/appsettings.TT02.json"],
            conflict.Evidence.Select(site => site.Path).Order(StringComparer.Ordinal)
        );
        var gate = Assert.Single(result.Findings, item => item.Code == "eformidling.disabledEnvironments");
        Assert.Contains("[development, production]", gate.Message, StringComparison.Ordinal);
        var disabled = EFormidlingConfig(RequireById(ProcessAfter(), "EFormidlingTask_Task_1"))
            .Elements()
            .Where(e => e.Name.LocalName == "disabled")
            .Select(e => e.Attribute("env")?.Value);
        Assert.Equal<string?>(["development", "production"], disabled);
    }

    [Fact]
    public async Task SecondRun_IsIdempotent()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        WriteEnableEFormidling(enabled: true);

        await Migrate();
        var afterFirst = _app.Read("config/process/process.bpmn");
        var second = await MigrateResult();
        var afterSecond = _app.Read("config/process/process.bpmn");

        // The first run stripped the legacy block, so the second run is a clean no-op: the process is
        // untouched, the single inserted task remains, and nothing is reported.
        Assert.Equal(afterFirst, afterSecond);
        Assert.Single(ProcessAfter().Elements(), e => e.Attribute("id")?.Value == "EFormidlingTask_Task_1");
        Assert.Empty(second.Messages);
    }

    [Fact]
    public async Task SecondRun_WithoutARegistration_StillReportsIt()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        WriteEnableEFormidling(enabled: true);
        var first = Assert.Single((await MigrateResult()).Findings, f => f.RequiresManualWork);

        var second = await MigrateResult();

        Assert.Empty(second.Edits);
        Assert.Equal(first, Assert.Single(second.Findings));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("""<altinn:disabled env="production">true</altinn:disabled>""", true)]
    [InlineData(
        """<altinn:disabled>true</altinn:disabled><altinn:disabled env="production">false</altinn:disabled>""",
        true
    )]
    [InlineData("<altinn:disabled>yes</altinn:disabled>", true)]
    [InlineData("<altinn:disabled>true</altinn:disabled>", false)]
    public async Task InstalledTaskWithoutRegistration_IsATodoWhereverItIsEnabled(string disabled, bool enabled)
    {
        // After the first run's edits, applicationmetadata.json has no legacy block left to start from.
        WriteAppWithInstalledTask(disabled);

        var result = await MigrateResult();

        Assert.Empty(result.Edits);
        if (enabled)
            Assert.Equal("eformidling.missingRegistration", Assert.Single(result.Findings).Code);
        else
            Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task InstalledTaskWithARegistration_NeedsNothing()
    {
        WriteAppWithInstalledTask(disabled: "");
        _app.Write("Program.cs", "services.AddEFormidling().WithMetadata<Metadata>();");

        var result = await MigrateResult();

        Assert.Empty(result.Edits);
        Assert.Empty(result.Findings);
    }

    /// <summary>An app the first run has upgraded: an eFormidling service task, and no legacy configuration.</summary>
    private void WriteAppWithInstalledTask(string disabled)
    {
        _app.Write("config/applicationmetadata.json", Metadata());
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                $"""
                    <bpmn:serviceTask id="EFormidlingTask_Task_1" name="Send med eFormidling">
                      <bpmn:extensionElements>
                        <altinn:taskExtension>
                          <altinn:taskType>eFormidling</altinn:taskType>
                          <altinn:eFormidlingConfig>
                            {disabled}
                            <altinn:receiver>910075918</altinn:receiver>
                          </altinn:eFormidlingConfig>
                        </altinn:taskExtension>
                      </bpmn:extensionElements>
                    </bpmn:serviceTask>
                """,
                EndEvent("EndEvent_1"),
                Flow("Flow_1", "Task_1", "EFormidlingTask_Task_1"),
                Flow("Flow_end", "EFormidlingTask_Task_1", "EndEvent_1")
            )
        );
    }

    [Fact]
    public async Task ServiceId_IsDroppedWithWarning()
    {
        _app.Write(
            "config/applicationmetadata.json",
            MetadataWithEFormidling([.. _fullConfig, "    \"serviceId\": \"DPO\""])
        );
        _app.Write("config/process/process.bpmn", LinearProcess());
        WriteEnableEFormidling(enabled: true);

        var warnings = await Migrate();
        var config = EFormidlingConfig(RequireById(ProcessAfter(), "EFormidlingTask_Task_1"));

        Assert.DoesNotContain(config.Elements(), e => e.Name.LocalName == "serviceId");
        Assert.Contains(warnings, w => w.Contains("serviceId", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedAfterWritingProcess_OnlyStripsLegacyConfigWhenTaskMatches(bool sameGate)
    {
        var metadata = MetadataWithEFormidling(_fullConfig);
        _app.Write("config/applicationmetadata.json", metadata);
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        WriteEnableEFormidling(enabled: true);
        await Migrate();
        var migrated = _app.Read("config/process/process.bpmn");

        // Simulate an interruption before legacy cleanup, and a possible edit before resuming.
        _app.Write("config/applicationmetadata.json", metadata);
        WriteEnableEFormidling(enabled: sameGate);
        var result = await MigrateResult();

        Assert.Equal(migrated, _app.Read("config/process/process.bpmn"));
        if (sameGate)
        {
            Assert.Empty(result.Todos);
            Assert.DoesNotContain(
                "eFormidling",
                _app.Read("config/applicationmetadata.json"),
                StringComparison.Ordinal
            );
            Assert.Contains(result.Warnings, w => w.Contains("already migrated", StringComparison.Ordinal));
        }
        else
        {
            Assert.NotEmpty(result.Todos);
            Assert.Equal(metadata, _app.Read("config/applicationmetadata.json"));
            Assert.Contains("EnableEFormidling", _app.Read("appsettings.json"));
        }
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
        _app.Write("config/applicationmetadata.json", metadata);
        _app.Write("config/process/process.bpmn", process);
        WriteEnableEFormidling(enabled: true);

        var result = await MigrateResult();

        Assert.NotEmpty(result.Todos);
        Assert.Equal(metadata, _app.Read("config/applicationmetadata.json"));
        Assert.Contains("EnableEFormidling", _app.Read("appsettings.json"));
        Assert.Equal(process, _app.Read("config/process/process.bpmn"));
    }

    [Fact]
    public async Task MissingRequiredValues_IsATodoButStillInsertsTask()
    {
        _app.Write(
            "config/applicationmetadata.json",
            MetadataWithEFormidling("    \"sendAfterTaskId\": \"Task_1\"", "    \"receiver\": \"910075918\"")
        );
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        WriteEnableEFormidling(enabled: true);

        var result = await MigrateResult();

        Assert.NotNull(ElementById(ProcessAfter(), "EFormidlingTask_Task_1"));
        var missing = Assert.Single(result.Findings, item => item.Code == "eformidling.missingRequiredFields");
        Assert.Equal(UpgradeFindingKind.Manual, missing.Kind);
        Assert.Equal(
            [
                "eFormidling.process",
                "eFormidling.standard",
                "eFormidling.typeVersion",
                "eFormidling.type",
                "eFormidling.securityLevel",
            ],
            missing.Evidence.Select(site => site.Symbol)
        );
    }

    [Fact]
    public async Task NoEFormidlingBlock_IsNoOp()
    {
        _app.Write(
            "config/applicationmetadata.json",
            """
            {
              "id": "ttd/myapp",
              "dataTypes": []
            }
            """
        );
        _app.Write("config/process/process.bpmn", LinearProcess());

        var result = await MigrateResult();

        Assert.Empty(result.Warnings);
        Assert.Empty(result.Todos);
        Assert.Null(ElementById(ProcessAfter(), "EFormidlingTask_Task_1"));
    }

    /// <summary>
    /// v8 evaluated a gateway after the task against the data model of the task's layout set, which the layout-set
    /// migration moves to defaultDataType in the task folder, not against the task's first form in
    /// applicationmetadata.json ("first").
    /// </summary>
    [Theory]
    [InlineData("""{ "defaultDataType": "second" }""", null)]
    [InlineData("""{ "DefaultDataType": "second" }""", null)]
    [InlineData(null, """{ "sets": [{ "id": "form", "dataType": "second", "tasks": ["Task_1"] }] }""")]
    [InlineData(
        """{ "defaultDataType": "second" }""",
        """{ "sets": [{ "id": "form", "dataType": "first", "tasks": ["Task_1"] }] }"""
    )]
    [InlineData("{}", """{ "sets": [{ "id": "form", "dataType": "second", "tasks": ["Task_1"] }] }""")]
    [InlineData("{ not json", """{ "sets": [{ "id": "form", "dataType": "second", "tasks": ["Task_1"] }] }""")]
    public async Task Gateway_IsPinnedToTheDataModelOfTheTasksUiSettings(string? taskFolderSettings, string? layoutSets)
    {
        WriteAppWithGatewayAfterTask1("first", "second");
        if (taskFolderSettings is not null)
            _app.Write("ui/Task_1/Settings.json", taskFolderSettings);
        if (layoutSets is not null)
            _app.Write("ui/layout-sets.json", layoutSets);

        var warnings = await Migrate();

        Assert.Equal("second", PinnedDataType());
        Assert.Contains("the data model of the task's UI settings", GatewayWarning(warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ui/Task_1/Settings.json")]
    [InlineData("ui/layout-sets.json")]
    public async Task UnreadableUiSettingsFile_IsReportedWithItsPath(string file)
    {
        WriteAppWithGatewayAfterTask1("first", "second");
        _app.Write(file, "{ not json");

        var result = await MigrateResult();

        var expectedCode = file.EndsWith("Settings.json", StringComparison.Ordinal)
            ? "process.unreadableModelSettings"
            : "process.unreadableModelMapping";
        var unreadable = Assert.Single(result.Findings, item => item.Code == expectedCode);
        Assert.Equal(UpgradeFindingKind.Warning, unreadable.Kind);
        Assert.Equal($"App/{file}", Assert.Single(unreadable.Evidence).Path);
    }

    [Fact]
    public async Task Gateway_ReportsAmbiguousTaskSettingsWithoutChoosingABinding()
    {
        WriteAppWithGatewayAfterTask1("first", "second");
        _app.Write("ui/Task_1/Settings.json", """{ "defaultDataType": "first", "DefaultDataType": "second" }""");

        var warnings = await Migrate();

        Assert.Null(PinnedDataType());
        Assert.Contains(warnings, w => w.Contains("ambiguous", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Gateway_WithNoDataModelInTheTasksUiSettings_IsLeftToTheDeveloper()
    {
        WriteAppWithGatewayAfterTask1("first", "second");

        var warnings = await Migrate();

        Assert.Null(PinnedDataType());
        Assert.Contains("so nothing was pinned", GatewayWarning(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LowercaseGateAndJsonComments_AreStrippedCleanly()
    {
        _app.Write("config/applicationmetadata.json", MetadataWithEFormidling(_fullConfig));
        _app.Write("config/process/process.bpmn", LinearProcess());
        _app.Write("Program.cs", "services.AddEFormidlingServices2<Metadata, Receiver>();");
        _app.Write(
            "appsettings.json",
            """
            {
              // Legacy gate
              "appSettings": {
                "enableEFormidling": true,
                "Other": 1,
              }
            }
            """
        );

        var result = await MigrateResult();

        Assert.Empty(result.Todos);
        var updated = _app.Read("appsettings.json");
        Assert.DoesNotContain("enableEFormidling", updated, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("// Legacy gate", updated, StringComparison.Ordinal);
        Assert.Contains("\"Other\": 1", updated, StringComparison.Ordinal);
    }
}
