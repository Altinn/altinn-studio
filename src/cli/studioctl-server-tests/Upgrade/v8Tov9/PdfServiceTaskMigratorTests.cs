using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class PdfServiceTaskMigratorTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<MigrationResult> MigrateResult() =>
        await TempAppFolder.ApplyAsync(
            new PdfServiceTaskMigrator(_app.Files, _app.Scan()).Plan(TestContext.Current.CancellationToken)
        );

    private async Task<IReadOnlyList<string>> Migrate() => (await MigrateResult()).Warnings;

    private async Task<IReadOnlyList<string>> MigrateTodos() => (await MigrateResult()).Todos;

    private XElement ProcessAfter()
    {
        var doc = XDocument.Parse(_app.Read("config/process/process.bpmn"));
        var root = doc.Root ?? throw new InvalidOperationException("process.bpmn has no root element");
        return root.Elements().Single(e => e.Name.LocalName == "process");
    }

    private static XElement? ElementById(XElement process, string id) =>
        process.Elements().FirstOrDefault(e => e.Attribute("id")?.Value == id);

    [Fact]
    public async Task PdfEnabledFormData_GetsPdfServiceTaskAndFlagStripped()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true), AttachmentDataType("file", false))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("StartEvent_1"),
                Task("Task_1", "data"),
                EndEvent("EndEvent_1"),
                Flow("Flow_start", "StartEvent_1", "Task_1"),
                Flow("Flow_end", "Task_1", "EndEvent_1")
            )
        );

        await Migrate();

        var process = ProcessAfter();

        // T --flow--> PdfTask_T --newFlow--> X
        var pdfTask = ElementById(process, "PdfTask_Task_1");
        Assert.NotNull(pdfTask);
        Assert.Equal("serviceTask", pdfTask.Name.LocalName);
        Assert.Equal("Lag PDF", pdfTask.Attribute("name")?.Value);
        Assert.Equal("pdf", pdfTask.Descendants().Single(e => e.Name.LocalName == "taskType").Value);
        Assert.Equal("Task_1", pdfTask.Descendants().Single(e => e.Name.LocalName == "taskId").Value);

        Assert.Equal("PdfTask_Task_1", ElementById(process, "Flow_end")?.Attribute("targetRef")?.Value);
        var newFlow = ElementById(process, "Flow_PdfTask_Task_1_to_EndEvent_1");
        Assert.Equal("EndEvent_1", newFlow?.Attribute("targetRef")?.Value);

        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LaterEditsMustPreserveThePdfBindingEvenWhenTaskIdsWereAlreadyConverted()
    {
        const string source = """
            {"dataTypes":[{"id":"model","taskIds":["Task_1"],"enablePdfCreation":true,
            "appLogic":{"classRef":"Form","autoCreate":true},"allowedContributers":[]}]}
            """;
        _app.Write(AppPaths.ProjectRelative(AppPaths.Metadata), source);
        _app.Write(
            AppPaths.ProjectRelative(AppPaths.Process),
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(_app.Root, token);
        var files = new AppFiles(workspace.Root);
        Assert.Empty(DataTypeTaskIdsMigration.Plan(await files.ReadMetadata(token)).Edits);
        var migrator = new PdfServiceTaskMigrator(
            files,
            new CSharpSourceScanner(Path.Combine(workspace.Root, AppPaths.App))
        );
        workspace.Journal.Apply("pdf", await migrator.Plan(token));
        var contributors = AllowedContributorsMigration.Plan(await files.ReadMetadata(token));
        workspace.Journal.For("contributors").Apply(contributors.Edits);

        var file = Path.Combine(workspace.Root, AppPaths.Metadata);
        var revised = await File.ReadAllTextAsync(file, token);
        Assert.Contains("allowedContributors", revised, StringComparison.Ordinal);
        Assert.DoesNotContain("enablePdfCreation", revised, StringComparison.Ordinal);
        var later = workspace.Journal.For("later");
        Assert.Throws<InvalidDataException>(() =>
            later.Write(file, revised.Replace("Task_1", "Task_2", StringComparison.Ordinal))
        );
        Assert.Throws<InvalidDataException>(() => later.Write(file, source));
        Assert.Throws<InvalidDataException>(() => later.Write(file, revised.Insert(1, "\"enablePdfCreation\":true,")));
        Assert.Equal(revised, await File.ReadAllTextAsync(file, token));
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
        _app.Write("config/applicationmetadata.json", metadata);
        _app.Write("config/process/process.bpmn", process);

        var result = await MigrateResult();

        Assert.True(result.RequiresManualFollowUp);
        Assert.Equal("metadata.pdfBinding", Assert.Single(result.Findings).Code);
        Assert.Equal(metadata, _app.Read("config/applicationmetadata.json"));
        Assert.Equal(process, _app.Read("config/process/process.bpmn"));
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
        var bytes = System.Text.Encoding.UTF8.GetBytes(source);
        _app.WriteBytes("config/applicationmetadata.json", bom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes);
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        Assert.False((await MigrateResult()).RequiresManualFollowUp);
        Assert.NotNull(ElementById(ProcessAfter(), "PdfTask_Task_1"));
        var process = _app.Read("config/process/process.bpmn");
        var updated = _app.ReadBytes("config/applicationmetadata.json");
        Assert.Equal(bom, updated is [0xEF, 0xBB, 0xBF, ..]);
        Assert.Equal(
            source.Replace("\"EnableP\\u0064fCreation\":true, ", "", StringComparison.Ordinal),
            _app.Read("config/applicationmetadata.json")
        );

        Assert.False((await MigrateResult()).RequiresManualFollowUp);
        Assert.Equal(updated, _app.ReadBytes("config/applicationmetadata.json"));
        Assert.Equal(process, _app.Read("config/process/process.bpmn"));
    }

    [Fact]
    public async Task AttachmentAndTaskLessDataTypes_WereLegacyNoOps_GetNoPdfTask()
    {
        // enablePdfCreation on an attachment (no classRef) or without a taskId never produced a PDF
        // in v8, so no service task is added - but the deprecated flag is still stripped.
        _app.Write(
            "config/applicationmetadata.json",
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
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );
        var processBefore = _app.Read("config/process/process.bpmn");

        var warnings = await Migrate();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
        Assert.Contains(warnings, w => w.Contains("no taskId", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TaskNotFoundInProcess_FlagIsKeptAndWarned()
    {
        // Stripping the flag when the service task could not be inserted would leave the app with
        // neither the v8 flag nor the v9 task, silently dropping PDF generation.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_Ghost", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        var result = await MigrateResult();

        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(result.Warnings, w => w.Contains("Task_Ghost", StringComparison.Ordinal));
        Assert.Contains(
            result.Todos,
            t => t.Contains("Could not insert the PDF service task", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task AmbiguousOutgoingFlows_FlagIsKeptAndWarned()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                Flow("Flow_a", "Task_1", "EndEvent_1"),
                Flow("Flow_b", "Task_1", "EndEvent_2"),
                EndEvent("EndEvent_1"),
                EndEvent("EndEvent_2")
            )
        );

        var warnings = await Migrate();

        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Contains("2 outgoing sequence flows", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AlreadyMigratedTask_CountsAsSatisfied_FlagIsStripped()
    {
        // A PdfTask left by a previous (partial) run counts as migrated, so a re-run can finish the
        // job and strip the flag.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                PdfServiceTask("PdfTask_Task_1"),
                Flow("Flow_end", "Task_1", "PdfTask_Task_1"),
                Flow("Flow_pdf", "PdfTask_Task_1", "EndEvent_1"),
                EndEvent("EndEvent_1")
            )
        );

        var warnings = await Migrate();

        Assert.Contains(warnings, w => w.Contains("already migrated", StringComparison.Ordinal));
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task DownstreamGatewayWithConditions_GetsConnectedDataTypeIdPinned()
    {
        // Gateways used to infer their data model from the current task; with the pdf task inserted
        // in front, the data task's form model must be pinned explicitly.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                Gateway("Gateway_1"),
                Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                ConditionalFlow(
                    "Flow_yes",
                    "Gateway_1",
                    "EndEvent_1",
                    "[\"equals\", [\"dataModel\", \"model.done\"], true]"
                ),
                ConditionalFlow(
                    "Flow_no",
                    "Gateway_1",
                    "EndEvent_2",
                    "[\"equals\", [\"dataModel\", \"model.done\"], false]"
                ),
                EndEvent("EndEvent_1"),
                EndEvent("EndEvent_2")
            )
        );

        var warnings = await Migrate();

        var gateway = ElementById(ProcessAfter(), "Gateway_1");
        Assert.Equal("model", gateway?.Descendants().Single(e => e.Name.LocalName == "connectedDataTypeId").Value);
        Assert.Contains(warnings, w => w.Contains("connectedDataTypeId", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GatewayWithExplicitDataType_IsLeftUntouched()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                """
                    <bpmn:exclusiveGateway id="Gateway_1">
                      <bpmn:extensionElements>
                        <altinn:gatewayExtension>
                          <altinn:connectedDataTypeId>other-model</altinn:connectedDataTypeId>
                        </altinn:gatewayExtension>
                      </bpmn:extensionElements>
                    </bpmn:exclusiveGateway>
                """,
                Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                ConditionalFlow("Flow_yes", "Gateway_1", "EndEvent_1", "[\"equals\", true, true]"),
                ConditionalFlow("Flow_no", "Gateway_1", "EndEvent_2", "[\"equals\", true, false]"),
                EndEvent("EndEvent_1"),
                EndEvent("EndEvent_2")
            )
        );

        await Migrate();

        var gateway = ElementById(ProcessAfter(), "Gateway_1");
        Assert.NotNull(gateway);
        var dataTypeIds = gateway.Descendants().Where(e => e.Name.LocalName == "connectedDataTypeId").ToList();
        Assert.Single(dataTypeIds);
        Assert.Equal("other-model", dataTypeIds[0].Value);
    }

    [Theory]
    [InlineData("ui/Task_1/Settings.json", """{ "defaultDataType": "model" }""")]
    [InlineData("ui/Task_1/Settings.json", """{ "DefaultDataType": "model" }""")]
    [InlineData("ui/layout-sets.json", """{ "sets": [{ "id": "form", "dataType": "model", "tasks": ["Task_1"] }] }""")]
    public async Task DownstreamGateway_IsPinnedToTheDataModelOfTheTasksUiSettings(string file, string content)
    {
        // v8 gateways read the data model the current task's UI settings name, not the first PDF data type.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(
                FormDataType("receipt", "Task_1", enablePdfCreation: true),
                FormDataType("model", "Task_1", enablePdfCreation: false)
            )
        );
        _app.Write(file, content);
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                Gateway("Gateway_1"),
                Flow("Flow_to_gw", "Task_1", "Gateway_1"),
                ConditionalFlow("Flow_yes", "Gateway_1", "EndEvent_1", "[\"equals\", [\"dataModel\", \"done\"], true]"),
                ConditionalFlow("Flow_no", "Gateway_1", "EndEvent_2", "[\"equals\", [\"dataModel\", \"done\"], false]"),
                EndEvent("EndEvent_1"),
                EndEvent("EndEvent_2")
            )
        );

        await Migrate();

        var gateway = ElementById(ProcessAfter(), "Gateway_1");
        Assert.Equal("model", gateway?.Descendants().Single(e => e.Name.LocalName == "connectedDataTypeId").Value);
    }

    [Fact]
    public async Task ProcessFileBom_IsPreserved_AndAbsenceStaysAbsent()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"));
        _app.WriteBytes("config/process/process.bpmn", [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(bpmn)]);

        await Migrate();
        Assert.True(
            _app.ReadBytes("config/process/process.bpmn") is [0xEF, 0xBB, 0xBF, ..],
            "expected the UTF-8 BOM to be preserved"
        );

        // And the inverse: a BOM-less file must not gain one.
        using var second = new TempAppFolder();
        second.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        second.Write("config/process/process.bpmn", bpmn);

        await TempAppFolder.ApplyAsync(
            new PdfServiceTaskMigrator(second.Files, second.Scan()).Plan(TestContext.Current.CancellationToken)
        );
        Assert.False(
            second.ReadBytes("config/process/process.bpmn") is [0xEF, 0xBB, 0xBF, ..],
            "expected no UTF-8 BOM to be introduced"
        );
    }

    [Fact]
    public async Task SecondRun_IsIdempotent()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        await Migrate();
        var processAfterFirst = _app.Read("config/process/process.bpmn");
        var metadataAfterFirst = _app.Read("config/applicationmetadata.json");

        await Migrate();

        Assert.Equal(processAfterFirst, _app.Read("config/process/process.bpmn"));
        Assert.Equal(metadataAfterFirst, _app.Read("config/applicationmetadata.json"));
    }

    [Fact]
    public async Task NonUtf8ProcessFile_IsRefused_NothingTouched()
    {
        // A legacy-encoded file must not be decoded lossily and rewritten: that would permanently
        // replace the non-ASCII content with U+FFFD.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = Process(
            Task("Task_1", "data"),
            "    <!-- norsk: blæh -->",
            Flow("Flow_end", "Task_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        _app.WriteBytes("config/process/process.bpmn", System.Text.Encoding.Latin1.GetBytes(bpmn));
        var processBytesBefore = _app.ReadBytes("config/process/process.bpmn");

        var todos = await MigrateTodos();

        Assert.Contains(todos, t => t.Contains("not valid UTF-8", StringComparison.Ordinal));
        Assert.Equal(processBytesBefore, _app.ReadBytes("config/process/process.bpmn"));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonUtf8Metadata_IsRefused_NothingTouched()
    {
        var metadata = Metadata(FormDataType("modæl", "Task_1", enablePdfCreation: true));
        _app.WriteBytes("config/applicationmetadata.json", System.Text.Encoding.Latin1.GetBytes(metadata));
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );
        var metadataBytesBefore = _app.ReadBytes("config/applicationmetadata.json");
        var processBefore = _app.Read("config/process/process.bpmn");

        var todos = await MigrateTodos();

        Assert.Contains(todos, t => t.Contains("not valid UTF-8", StringComparison.Ordinal));
        Assert.Equal(metadataBytesBefore, _app.ReadBytes("config/applicationmetadata.json"));
        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
    }

    [Fact]
    public async Task MultipleProcessElements_WarnsAndKeepsFlag_ProcessUntouched()
    {
        // Multiple <process> elements form a legal BPMN collaboration; the migrator cannot know
        // which one to rewrite and must skip with an actionable message instead of throwing.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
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
        _app.Write("config/process/process.bpmn", bpmn);

        var warnings = await Migrate();

        Assert.Contains(warnings, w => w.Contains("2 <process> element(s)", StringComparison.Ordinal));
        Assert.Equal(bpmn, _app.Read("config/process/process.bpmn"));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DuplicateTaskIds_WarnsAndKeepsFlag_ProcessUntouched()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = Process(
            Task("Task_1", "data"),
            Task("Task_1", "data"),
            Flow("Flow_end", "Task_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        _app.Write("config/process/process.bpmn", bpmn);

        var warnings = await Migrate();

        Assert.Contains(warnings, w => w.Contains("occurs 2 times", StringComparison.Ordinal));
        Assert.Equal(bpmn, _app.Read("config/process/process.bpmn"));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CrlfProcessFileWithoutTrailingNewline_KeepsBothTraits()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
            .ReplaceLineEndings("\r\n");
        Assert.False(bpmn.EndsWith('\n')); // fixture sanity: the builder emits no trailing newline
        _app.Write("config/process/process.bpmn", bpmn);

        await Migrate();

        var after = _app.Read("config/process/process.bpmn");
        Assert.Contains("PdfTask_Task_1", after, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', after.Replace("\r\n", string.Empty)); // every newline is CRLF
        Assert.False(after.EndsWith('\n'), "expected no trailing newline to be introduced");
    }

    [Fact]
    public async Task LfProcessFileWithTrailingNewline_KeepsBothTraits()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn =
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
                .ReplaceLineEndings("\n") + "\n";
        _app.Write("config/process/process.bpmn", bpmn);

        await Migrate();

        var after = _app.Read("config/process/process.bpmn");
        Assert.Contains("PdfTask_Task_1", after, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', after);
        Assert.EndsWith("\n", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunThatChangesNothing_DoesNotRewriteTheProcessFile()
    {
        // Already-migrated task: the run strips the flag but must not reformat the process file.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = Process(
            Task("Task_1", "data"),
            PdfServiceTask("PdfTask_Task_1"),
            Flow("Flow_end", "Task_1", "PdfTask_Task_1"),
            Flow("Flow_pdf", "PdfTask_Task_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        _app.Write("config/process/process.bpmn", bpmn);
        var processBytesBefore = _app.ReadBytes("config/process/process.bpmn");

        await Migrate();

        Assert.Equal(processBytesBefore, _app.ReadBytes("config/process/process.bpmn"));
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task TaskIdRefersToNonTaskElement_IsSkippedAndFlagKept()
    {
        // A stale/colliding taskId that names a gateway (or event) rather than a task must not have a
        // pdf service task spliced after it - that would move PDF generation to a wrong point. The
        // gateway has a single outgoing flow, so without the type guard it would have been rewritten.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Gateway_1", enablePdfCreation: true))
        );
        var bpmn = Process(
            Task("Task_1", "data"),
            Gateway("Gateway_1"),
            Flow("Flow_to_gw", "Task_1", "Gateway_1"),
            Flow("Flow_end", "Gateway_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        _app.Write("config/process/process.bpmn", bpmn);

        var warnings = await Migrate();

        Assert.Null(ElementById(ProcessAfter(), "PdfTask_Gateway_1"));
        Assert.Equal(bpmn, _app.Read("config/process/process.bpmn"));
        Assert.Contains(warnings, w => w.Contains("not a task", StringComparison.Ordinal));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MalformedMetadataJson_IsRefused_NothingTouched()
    {
        // Invalid JSON must produce an actionable warning, not an unhandled exception (which would
        // abort the whole upgrade run).
        var metadata = "{ \"dataTypes\": [ }";
        _app.Write("config/applicationmetadata.json", metadata);
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        var todos = await MigrateTodos();

        Assert.Contains(todos, t => t.Contains("not valid JSON", StringComparison.Ordinal));
        Assert.Equal(metadata, _app.Read("config/applicationmetadata.json"));
    }

    [Fact]
    public async Task MalformedProcessXml_IsRefused_FlagKept()
    {
        // Invalid BPMN XML must produce an actionable warning and leave the flag in place, not throw.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = "<root><child></root>";
        _app.Write("config/process/process.bpmn", bpmn);

        var todos = await MigrateTodos();

        Assert.Contains(todos, t => t.Contains("not valid XML", StringComparison.Ordinal));
        Assert.Equal(bpmn, _app.Read("config/process/process.bpmn"));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CleanMigration_DoesNotRequireManualAction()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        var result = await MigrateResult();

        Assert.Empty(result.Todos);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task SkippedTask_RequiresManualAction()
    {
        // The task can't be found, so the flag is kept - the developer must finish the migration.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_Ghost", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        var result = await MigrateResult();

        Assert.NotEmpty(result.Todos);
    }

    [Fact]
    public async Task LegacyNoOp_DoesNotRequireManualAction()
    {
        // enablePdfCreation on an attachment was a no-op in v8; stripping it is a clean outcome, not
        // something needing manual follow-up.
        _app.Write("config/applicationmetadata.json", Metadata(AttachmentDataType("file", enablePdfCreation: true)));
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        var result = await MigrateResult();

        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task ExistingPdfTaskIdCollidesWithNonPdfElement_IsSkippedAndFlagKept()
    {
        // The "already migrated" short-circuit must not fire for an unrelated element that merely
        // shares the id - stripping the flag then would drop PDF generation with no task to replace it.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = Process(
            Task("Task_1", "data"),
            Task("PdfTask_Task_1", "data"), // collides with the id the migrator would generate
            Flow("Flow_end", "Task_1", "EndEvent_1"),
            EndEvent("EndEvent_1")
        );
        _app.Write("config/process/process.bpmn", bpmn);

        var warnings = await Migrate();

        Assert.Equal(bpmn, _app.Read("config/process/process.bpmn"));
        Assert.Contains(warnings, w => w.Contains("not a PDF service task", StringComparison.Ordinal));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExistingNewFlowIdCollision_IsSkippedAndFlagKept()
    {
        // The generated flow id (Flow_PdfTask_{taskId}_to_{target}) must not duplicate an existing id,
        // which would produce invalid BPMN.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        var bpmn = Process(
            StartEvent("StartEvent_1"),
            Task("Task_1", "data"),
            EndEvent("EndEvent_1"),
            Flow("Flow_start", "StartEvent_1", "Task_1"),
            Flow("Flow_end", "Task_1", "EndEvent_1"),
            Flow("Flow_PdfTask_Task_1_to_EndEvent_1", "StartEvent_1", "EndEvent_1") // collides with newFlowId
        );
        _app.Write("config/process/process.bpmn", bpmn);

        var warnings = await Migrate();

        Assert.Equal(bpmn, _app.Read("config/process/process.bpmn"));
        Assert.Contains(warnings, w => w.Contains("already exists", StringComparison.Ordinal));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultTemplateMetadata_GetsNoPdfTaskAndFlagStripped()
    {
        // A freshly-scaffolded app's form data type sets enablePdfCreation to false, so the migrator
        // adds no PDF service task (there is no process file, which would otherwise be a to-do) and only
        // removes the flag. The fixture is a verbatim copy of
        // src/App/template/v8/src/App/config/applicationmetadata.json; its [ORG]/[APP] placeholders are
        // valid JSON string values and irrelevant to this migrator.
        var metadata = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Upgrade/v8Tov9/TestData/template-appmetadata.json"),
            TestContext.Current.CancellationToken
        );
        _app.Write("config/applicationmetadata.json", metadata);

        var result = await MigrateResult();

        Assert.Empty(result.Warnings);
        Assert.Empty(result.Todos);
        Assert.Equal(
            metadata
                .Split('\n')
                .Where(line => !line.Contains("\"enablePdfCreation\": false,", StringComparison.Ordinal)),
            _app.Read("config/applicationmetadata.json").Split('\n')
        );
    }

    [Fact]
    public async Task MissingFlagOnFormData_GetsNoPdfServiceTask()
    {
        // v8 counted a missing flag as true, but the upgrade does not: on a re-run it cannot tell a missing
        // flag from a false that the first run removed.
        var metadata = Metadata(
            """
                {
                  "id": "model",
                  "taskId": "Task_1",
                  "appLogic": {
                    "classRef": "Altinn.App.Models.model"
                  }
                }
            """
        );
        _app.Write("config/applicationmetadata.json", metadata);
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Todos);
        Assert.Equal(metadata, _app.Read("config/applicationmetadata.json"));
    }

    [Fact]
    public async Task ExplicitFalseOnFormData_GetsNoPdfTaskAndFlagStripped()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: false))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Todos);
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task SecondRun_AfterExplicitFalseWasStripped_AddsNoPdfTask()
    {
        // The first run removes the false, so the second sees no flag at all, and must still add nothing.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: false))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );
        var processBefore = _app.Read("config/process/process.bpmn");

        await MigrateResult();
        var metadataAfterFirst = _app.Read("config/applicationmetadata.json");
        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.Equal(metadataAfterFirst, _app.Read("config/applicationmetadata.json"));
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task MissingFlagOnAttachmentOrTaskLessData_GetsNoPdfTaskAndNoWarning()
    {
        // As on a form data type, a missing flag means no PDF here, so unlike an explicit flag it is not
        // worth a warning.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(
                """
                    {
                      "id": "file",
                      "maxCount": 1
                    }
                """,
                """
                    {
                      "id": "stateless-model",
                      "appLogic": {
                        "classRef": "Altinn.App.Models.Stateless"
                      }
                    }
                """
            )
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task FlagWithUnexpectedCasing_IsDetectedAndMigrated()
    {
        // v8 binds applicationmetadata.json with Newtonsoft (case-insensitive), so a hand-edited
        // "EnablePdfCreation" generated PDFs under v8 and must be migrated, not silently ignored.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(
                """
                    {
                      "id": "model",
                      "taskId": "Task_1",
                      "EnablePdfCreation": true,
                      "appLogic": {
                        "autoCreate": true,
                        "classRef": "Altinn.App.Models.model"
                      }
                    }
                """
            )
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(Task("Task_1", "data"), Flow("Flow_end", "Task_1", "EndEvent_1"), EndEvent("EndEvent_1"))
        );

        await Migrate();

        Assert.NotNull(ElementById(ProcessAfter(), "PdfTask_Task_1"));
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.OrdinalIgnoreCase
        );
    }

    // A task whose settings name a custom PDF layout (pages.pdfLayoutName) had its legacy PDF rendered from
    // that layout; a PDF service task in automatic mode (autoPdfTaskIds) ignores it. The fixture is modeled on
    // a production v8 app: its data task's PDF layout has legacy Summary components pointing at components
    // on another page and Summary2 page summaries without a taskId, which all resolved against the task
    // folder. In the PDF service task's own layout set, as Altinn Studio sets up a custom PDF, they must name
    // the task instead.

    private const string DataTaskFolder = "ui/Task_1";
    private const string PdfTaskFolder = "ui/PdfTask_Task_1";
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

    /// <summary>The fixture's PDF layout components, with the references they make into the task's pages.</summary>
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

    /// <param name="pdfLayoutName">The raw JSON value of pages.pdfLayoutName, or null to leave it out.</param>
    /// <param name="defaultDataType">The folder's data type; v8 layout sets keep it in layout-sets.json.</param>
    private static string LayoutSettings(
        string? pdfLayoutName = "\"pdfReceipt\"",
        string? defaultDataType = "datamodel"
    )
    {
        var order = string.Join(", ", _pageOrder.Select(page => $"\"{page}\""));
        var pdfLayout = pdfLayoutName is null ? "" : $",\n    \"pdfLayoutName\": {pdfLayoutName}";
        var dataType = defaultDataType is null ? "" : $",\n  \"defaultDataType\": \"{defaultDataType}\"";
        return $$"""
            {
              "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layoutSettings.schema.v1.json",
              "pages": {
                "excludeFromPdf": ["01_Intro"],
                "order": [{{order}}],
                "showProgress": true{{pdfLayout}}
              }{{dataType}}
            }
            """;
    }

    /// <summary>
    /// Writes the fixture task's UI folder: its settings, its pages and its PDF layout, which gets
    /// <paramref name="extraPdfComponents"/> after the fixture's own.
    /// </summary>
    private void WriteTaskUi(string folder, string settings, params string[] extraPdfComponents)
    {
        _app.Write($"{folder}/Settings.json", settings);
        foreach (var page in _pageOrder)
        {
            // The components the PDF layout's legacy Summary components point at are on this page.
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
            _app.Write($"{folder}/layouts/{page}.json", Layout(components));
        }

        // With a byte order mark, which the PDF service task's PDF layout keeps.
        _app.WriteBytes(
            $"{folder}/layouts/pdfReceipt.json",
            [
                0xEF,
                0xBB,
                0xBF,
                .. System.Text.Encoding.UTF8.GetBytes(Layout([.. _pdfReceiptComponents, .. extraPdfComponents])),
            ]
        );
    }

    /// <summary>
    /// The fixture's metadata: its data model and the (no-op) attachment type both have enablePdfCreation,
    /// as in the production app.
    /// </summary>
    private void WriteMetadataForTask1()
    {
        _app.Write(
            "config/applicationmetadata.json",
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
        );
    }

    private void WriteDataThenFeedbackProcess() =>
        _app.Write(
            "config/process/process.bpmn",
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

    /// <summary>Every file in the app folder <paramref name="folder"/>, by relative path, with its bytes.</summary>
    private SortedDictionary<string, byte[]> Files(string folder)
    {
        var root = Path.Combine(_app.Root, "App", folder);
        return new SortedDictionary<string, byte[]>(
            Directory
                .EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(file => Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllBytes),
            StringComparer.Ordinal
        );
    }

    private bool FolderExists(string folder) => Directory.Exists(Path.Combine(_app.Root, "App", folder));

    /// <summary>The PDF service task inserted after <paramref name="taskId"/>.</summary>
    private XElement PdfTaskAfter(string taskId) =>
        ElementById(ProcessAfter(), $"PdfTask_{taskId}")
        ?? throw new InvalidOperationException($"No PDF service task was inserted after {taskId}");

    private JsonNode Json(string file) =>
        JsonNode.Parse(
            _app.Read(file),
            documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }
        ) ?? throw new InvalidOperationException($"{file} holds no JSON");

    /// <summary>The components of the layout in the app file <paramref name="layoutFile"/>.</summary>
    private List<JsonNode> Components(string layoutFile) =>
        Json(layoutFile)["data"]?["layout"]?.AsArray().OfType<JsonNode>().ToList()
        ?? throw new InvalidOperationException($"{layoutFile} is not a layout");

    private static JsonNode ComponentById(IEnumerable<JsonNode> components, string id) =>
        components.Single(component => component["id"]?.GetValue<string>() == id);

    private static bool HasAutoPdfTaskIds(XElement pdfTask) =>
        pdfTask.Descendants().Any(e => e.Name.LocalName is "pdfConfig" or "autoPdfTaskIds");

    /// <summary>The files of the layout set Altinn Studio creates for a custom PDF named pdfReceipt.</summary>
    private static readonly string[] _pdfTaskLayoutSet = ["Settings.json", "layouts/pdfReceipt.json"];

    [Fact]
    public async Task TaskWithCustomPdfLayout_GetsALayoutSetPointingAtTheTask()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        var taskFolderBefore = Files(DataTaskFolder);

        var result = await MigrateResult();

        // T --flow--> PdfTask_T --newFlow--> X, with no autoPdfTaskIds: the service task renders its own layout set.
        var process = ProcessAfter();
        var pdfTask = ElementById(process, "PdfTask_Task_1");
        Assert.NotNull(pdfTask);
        Assert.Equal("pdf", pdfTask.Descendants().Single(e => e.Name.LocalName == "taskType").Value);
        Assert.False(HasAutoPdfTaskIds(pdfTask), "a PDF service task with a layout set must not be in automatic mode");
        Assert.Equal("PdfTask_Task_1", ElementById(process, "SequenceFlow_2")?.Attribute("targetRef")?.Value);
        Assert.Equal("Task_2", ElementById(process, "Flow_PdfTask_Task_1_to_Task_2")?.Attribute("targetRef")?.Value);

        // The layout set Altinn Studio creates for a custom PDF: the PDF layout and settings naming it, bound to
        // the task's data model. No page is listed, since v9 shows the pages in pages.order while the task runs.
        // None of the task's pages are copied.
        Assert.Equal(_pdfTaskLayoutSet, Files(PdfTaskFolder).Keys);
        var settings = Json($"{PdfTaskFolder}/Settings.json");
        Assert.Equal("pdfReceipt", settings["pages"]?["pdfLayoutName"]?.GetValue<string>());
        Assert.Equal("[]", settings["pages"]?["order"]?.ToJsonString());
        Assert.Equal("datamodel", settings["defaultDataType"]?.GetValue<string>());

        // Every summary now names Task_1. The page summaries only gained the taskId; the legacy Summary
        // components, which cannot show another task's components, became Summary2 component summaries.
        var pdfLayout = Components($"{PdfTaskFolder}/layouts/pdfReceipt.json");
        Assert.Equal<string?>(
            ["InstanceInformation", "Header", .. Enumerable.Repeat("Summary2", 10)],
            pdfLayout.Select(c => c["type"]?.GetValue<string>())
        );
        var targets = pdfLayout.Skip(2).Select(c => c["target"]).ToList();
        Assert.All(targets, target => Assert.Equal("Task_1", target?["taskId"]?.GetValue<string>()));
        Assert.Equal<string?>(
            ["component", "component", "component", .. Enumerable.Repeat("page", 7)],
            targets.Select(target => target?["type"]?.GetValue<string>())
        );
        Assert.Equal<string?>(
            ["02ContactInformation", "02CooperatingBusinessesHeader", "02CooperatingBusinesses", .. _pageOrder[2..9]],
            targets.Select(target => target?["id"]?.GetValue<string>())
        );
        Assert.Equal(
            """[{"componentId":"02CooperatingBusinessesSearch","hidden":true}]""",
            ComponentById(pdfLayout, "02PdfReceiptBusinesses")["overrides"]?.ToJsonString()
        );
        Assert.True(
            _app.ReadBytes($"{PdfTaskFolder}/layouts/pdfReceipt.json") is [0xEF, 0xBB, 0xBF, ..],
            "expected the PDF layout's byte order mark to be kept"
        );

        // The data task's own PDF layout, which the PDF no longer uses, is gone; the rest of its folder is not.
        var taskFolderAfter = Files(DataTaskFolder);
        Assert.Equal(taskFolderBefore.Keys.Where(path => path != "layouts/pdfReceipt.json"), taskFolderAfter.Keys);
        Assert.Equal(LayoutSettings(pdfLayoutName: null), _app.Read($"{DataTaskFolder}/Settings.json"));
        Assert.All(
            taskFolderAfter.Where(file => file.Key != "Settings.json"),
            file => Assert.Equal(taskFolderBefore[file.Key], file.Value)
        );
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
        Assert.Empty(result.Todos);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Contains(
            result.Warnings,
            w =>
                w.Contains("a layout set of its own in App/ui/PdfTask_Task_1", StringComparison.Ordinal)
                && w.Contains(
                    "Removed pdfLayoutName and layouts/pdfReceipt.json from App/ui/Task_1",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(
            result.Warnings,
            w =>
                w.Contains(
                    "[02PdfReceiptContactInformation, 02PdfReceiptBusinessesHeader, 02PdfReceiptBusinesses]",
                    StringComparison.Ordinal
                ) && w.Contains("may look different", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task AfterLayoutSetMigration_PdfTaskLayoutSetKeepsTheTasksDataModel()
    {
        // The upgrade runs the layout-set migration before this one, so a v8 layout set has become the
        // task folder the PDF service task's layout set is made from, including the defaultDataType its
        // settings need to bind the task's data model.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        _app.Write(
            "ui/layout-sets.json",
            """
            {
              "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layout-sets.schema.v1.json",
              "sets": [
                {
                  "id": "form",
                  "dataType": "datamodel",
                  "tasks": ["Task_1"]
                }
              ],
              "uiSettings": {}
            }
            """
        );
        WriteTaskUi("ui/form", LayoutSettings(defaultDataType: null));

        var layoutSets = _app.MoveLayouts();
        var result = await MigrateResult();

        Assert.True(layoutSets.LayoutSetsDeleted);
        Assert.Empty(result.Todos);
        Assert.False(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
        Assert.Equal(_pdfTaskLayoutSet, Files(PdfTaskFolder).Keys);
        var settings = Json($"{PdfTaskFolder}/Settings.json");
        Assert.Equal("datamodel", settings["defaultDataType"]?.GetValue<string>());
        Assert.Equal("pdfReceipt", settings["pages"]?["pdfLayoutName"]?.GetValue<string>());
        Assert.Null(Json($"{DataTaskFolder}/Settings.json")["pages"]?["pdfLayoutName"]);
        Assert.DoesNotContain("layouts/pdfReceipt.json", Files(DataTaskFolder).Keys);
    }

    private void WritePartialLayoutMigration(bool copyRequired)
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        _app.Write(
            "ui/layout-sets.json",
            """
            { "sets": [
              { "id": "form", "dataType": "datamodel", "tasks": ["Task_1"] },
              { "id": "other", "tasks": ["other"] }
            ] }
            """
        );
        _app.Write("ui/other/Settings.json", "{}");
        WriteTaskUi(
            "ui/form",
            LayoutSettings(defaultDataType: null),
            copyRequired ? ["""{ "id": "nav", "type": "NavigationBar" }"""] : []
        );

        var plan = _app.MoveLayouts();
        Assert.False(plan.LayoutSetsDeleted);
        Assert.Equal("other", Assert.Single(plan.Findings).Subject);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CustomPdfUsesVerifiedTaskFolderWhileAnUnrelatedBindingIsPending(bool copyRequired)
    {
        WritePartialLayoutMigration(copyRequired);
        var original = _app.ReadBytes("ui/form/layouts/pdfReceipt.json");

        var result = await MigrateResult();

        Assert.False(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
        Assert.Equal("datamodel", Json($"{PdfTaskFolder}/Settings.json")["defaultDataType"]?.GetValue<string>());
        Assert.Equal(
            "pdfReceipt",
            Json($"{PdfTaskFolder}/Settings.json")["pages"]?["pdfLayoutName"]?.GetValue<string>()
        );
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
        Assert.Equal(original, _app.ReadBytes("ui/form/layouts/pdfReceipt.json"));
        Assert.Equal(original, _app.ReadBytes($"{DataTaskFolder}/layouts/pdfReceipt.json"));
        Assert.Equal(copyRequired, result.RequiresManualFollowUp);
        Assert.Empty(_app.MoveLayouts().Edits);
        var servicePages = await ServiceTaskPageMigration.Plan(_app.Files);
        Assert.Empty(servicePages.Findings);
        Assert.Empty(servicePages.Edits);
        var repeat = await MigrateResult();
        Assert.Empty(repeat.Edits);
        Assert.Equal(copyRequired, repeat.RequiresManualFollowUp);
        if (copyRequired)
            Assert.Contains(repeat.Findings, f => f.Code == "pdf.reviewCopiedFolder");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CustomPdfWaitsWhenTheCopiedTaskFolderIsIncompleteOrDivergent(bool missing)
    {
        WritePartialLayoutMigration(copyRequired: false);
        var page = $"{DataTaskFolder}/layouts/{_pageOrder[0]}.json";
        if (missing)
            File.Delete(Path.Combine(_app.Root, "App", page));
        else
            _app.Write(page, "{}");

        var result = await MigrateResult();

        Assert.Contains(result.Findings, f => f.Code == "pdf.pendingLayoutSet");
        Assert.True(result.RequiresManualFollowUp);
        Assert.Empty(result.Edits);
        Assert.False(FolderExists(PdfTaskFolder));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LayoutSetMigrationHeldBack_TaskWithCustomPdfLayout_IsSkippedUntilRerun()
    {
        // With layout-sets.json still in place the task has no task folder yet. Keep the flag, and migrate
        // the task once a re-run of the upgrade has moved the layout set.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        _app.Write(
            "ui/layout-sets.json",
            """{ "sets": [{ "id": "form", "dataType": "datamodel", "tasks": ["Task_1"] }] }"""
        );
        WriteTaskUi("ui/form", LayoutSettings(defaultDataType: null));
        var processBefore = _app.Read("config/process/process.bpmn");

        var heldBack = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.False(FolderExists(PdfTaskFolder));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(heldBack.Warnings, w => w.Contains("layout set 'form'", StringComparison.Ordinal));
        Assert.Contains(heldBack.Todos, t => t.Contains("[Task_1]", StringComparison.Ordinal));

        _app.MoveLayouts();
        var rerun = await MigrateResult();

        Assert.Empty(rerun.Todos);
        Assert.False(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
        Assert.Equal(_pdfTaskLayoutSet, Files(PdfTaskFolder).Keys);
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LayoutSetMigrationHeldBack_TaskWithoutCustomPdfLayout_GetsAutomaticPdfTask()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        _app.Write(
            "ui/layout-sets.json",
            """{ "sets": [{ "id": "form", "dataType": "datamodel", "tasks": ["Task_1"] }] }"""
        );
        WriteTaskUi("ui/form", LayoutSettings(pdfLayoutName: null, defaultDataType: null));

        var result = await MigrateResult();

        var pdfTask = PdfTaskAfter("Task_1");
        Assert.Equal("Task_1", pdfTask.Descendants().Single(e => e.Name.LocalName == "taskId").Value);
        Assert.False(FolderExists(PdfTaskFolder));
        Assert.Empty(result.Todos);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task TasksWithAndWithoutCustomPdfLayout_EachGetTheirOwnMode()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(
                FormDataType("model1", "Task_1", enablePdfCreation: true),
                FormDataType("model2", "Task_2", enablePdfCreation: true)
            )
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                Task("Task_2", "data"),
                EndEvent("EndEvent_1"),
                Flow("Flow_1", "Task_1", "Task_2"),
                Flow("Flow_2", "Task_2", "EndEvent_1")
            )
        );
        WriteTaskUi(DataTaskFolder, LayoutSettings(defaultDataType: "model1"));
        WriteTaskUi("ui/Task_2", LayoutSettings(pdfLayoutName: null, defaultDataType: "model2"));

        var result = await MigrateResult();

        Assert.False(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
        Assert.Equal("Task_2", PdfTaskAfter("Task_2").Descendants().Single(e => e.Name.LocalName == "taskId").Value);
        Assert.Equal(_pdfTaskLayoutSet, Files(PdfTaskFolder).Keys);
        Assert.Equal("model1", Json($"{PdfTaskFolder}/Settings.json")["defaultDataType"]?.GetValue<string>());
        Assert.False(FolderExists("ui/PdfTask_Task_2"));
        Assert.Empty(result.Todos);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("null")]
    public async Task EmptyPdfLayoutName_GetsAutomaticPdfTask(string pdfLayoutName)
    {
        // The frontend only renders a custom layout for a non-empty pdfLayoutName.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings(pdfLayoutName));

        var result = await MigrateResult();

        Assert.True(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
        Assert.False(FolderExists(PdfTaskFolder));
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("{ \"pages\": { \"pdfLayoutName\": \"pdfReceipt\" ", "not valid JSON")]
    [InlineData("{ \"pages\": { \"pdfLayoutName\": true } }", "not a string")]
    [InlineData("""{"defaultDataType":"first","DefaultDataType":"second"}""", "ambiguous")]
    public async Task UnreadableTaskSettings_AreSkippedAndFlagKept(string settings, string reason)
    {
        // Without knowing whether the task customized its PDF, neither mode is known to be faithful.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, settings);
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.False(FolderExists(PdfTaskFolder));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(result.Warnings, w => w.Contains(reason, StringComparison.Ordinal));
        Assert.Contains(
            result.Todos,
            t => t.Contains("Could not insert the PDF service task", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("layouts/pdfReceipt.json")]
    [InlineData("Settings.json")]
    public async Task TaskFileThatIsNotUtf8_IsNamedAndFlagKept(string file)
    {
        // The PDF service task's layout set is written from both files, so they must decode as UTF-8, and the
        // warning names the one that does not.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        var path = $"{DataTaskFolder}/{file}";
        var text = _app.Read(path);
        var split = text.IndexOf("\"https://", StringComparison.Ordinal) + 1;
        _app.WriteBytes(
            path,
            [
                .. System.Text.Encoding.UTF8.GetBytes(text[..split]),
                0xFF,
                .. System.Text.Encoding.UTF8.GetBytes(text[split..]),
            ]
        );
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.False(FolderExists(PdfTaskFolder));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(result.Warnings, w => w.Contains($"App/{path} cannot be read", StringComparison.Ordinal));
        Assert.Contains(
            result.Todos,
            t => t.Contains("Could not insert the PDF service task", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(
        """{ "id": "contact", "type": "Paragraph", "textResourceBindings": { "title": ["concat", "Kontakt: ", ["component", "02NameContactperson"]] } }""",
        "component 'contact' refers to component '02NameContactperson'"
    )]
    [InlineData(
        """{ "id": "more", "type": "Paragraph", "textResourceBindings": { "title": ["linkToPage", "Mer", "03_Behovsbeskrivelse"] } }""",
        "component 'more' links to page '03_Behovsbeskrivelse'"
    )]
    [InlineData(
        """{ "id": "maybe", "type": "Paragraph", "hidden": ["equals", ["displayValue", ["concat", "02", "NameContactperson"]], "x"] }""",
        "component 'maybe' refers to a component through an expression the upgrade cannot resolve"
    )]
    [InlineData("""{ "id": "nav", "type": "NavigationBar" }""", "component 'nav' is a NavigationBar")]
    public async Task PdfLayoutNeedingTheTaskFolder_GetsACopyOfItAndATodo(string component, string reason)
    {
        // The PDF layout cannot leave the task folder, so the PDF service task renders it from a copy of the
        // whole folder, as before the upgrade - and the conversion is left to a to-do that says what is left.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings(), component);
        var taskFolderBefore = Files(DataTaskFolder);

        var result = await MigrateResult();

        // The copy lists no pages, since v9 shows the pages in pages.order while the task runs.
        Assert.False(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
        var copy = Files(PdfTaskFolder);
        Assert.Equal(taskFolderBefore.Keys, copy.Keys);
        Assert.All(
            copy.Where(file => file.Key != "Settings.json"),
            file => Assert.Equal(taskFolderBefore[file.Key], file.Value)
        );
        Assert.Equal(
            """{"excludeFromPdf":["01_Intro"],"order":[],"showProgress":true,"pdfLayoutName":"pdfReceipt"}""",
            Json($"{PdfTaskFolder}/Settings.json")["pages"]?.ToJsonString()
        );
        Assert.Equal("datamodel", Json($"{PdfTaskFolder}/Settings.json")["defaultDataType"]?.GetValue<string>());
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
        var decision = Assert.Single(result.Findings, f => f.Code == "pdf.reviewCopiedFolder");
        var details = Assert.IsType<PdfFolderCopy>(decision.Detail);
        Assert.Equal("Task_1", decision.Subject);
        Assert.Equal(new PdfLayoutLocation("Task_1", "pdfReceipt"), Assert.Single(decision.Evidence).Pdf);
        Assert.Equal(PdfSourceDisposition.Removed, details.Original?.Disposition);
        Assert.Single(details.Blockers);
        Assert.Equal(_pageOrder.Length + 1, details.Transfers.Count);
        foreach (var name in _pageOrder)
        {
            var page = $"App/{DataTaskFolder}/layouts/{name}.json";
            var target = $"App/{PdfTaskFolder}/layouts/{name}.json";
            Assert.Contains(new LayoutPageTransfer(page, [page], [page, target]), details.Transfers);
        }
        const string pdf = $"App/{DataTaskFolder}/layouts/pdfReceipt.json";
        const string copyOfPdf = $"App/{PdfTaskFolder}/layouts/pdfReceipt.json";
        Assert.Contains(new LayoutPageTransfer(pdf, [pdf], [copyOfPdf]), details.Transfers);
        var todo = Assert.Single(result.Todos);
        Assert.Contains(reason, todo, StringComparison.Ordinal);
        Assert.Contains(
            "copied App/ui/Task_1 to App/ui/PdfTask_Task_1, with an empty pages.order",
            todo,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "Removed pdfLayoutName and layouts/pdfReceipt.json from App/ui/Task_1",
            todo,
            StringComparison.Ordinal
        );
        Assert.Contains("target.taskId", todo, StringComparison.Ordinal);
        Assert.Contains("https://docs.altinn.studio/", todo, StringComparison.Ordinal);

        // The flag and the data task's PDF layout are gone. The copy still has the same dependency.
        var afterFirst = Files("");
        var second = await MigrateResult();
        var review = Assert.Single(second.Findings, f => f.Code == "pdf.reviewCopiedFolder");
        Assert.Equal(details with { Original = null, Transfers = default }, review.Detail);
        Assert.Equal(decision.ActionId, review.ActionId);
        Assert.Equal(decision.Evidence, review.Evidence);
        var outstanding = Assert.Single(second.Todos);
        Assert.Contains(reason, outstanding, StringComparison.Ordinal);
        Assert.Contains("App/ui/PdfTask_Task_1", outstanding, StringComparison.Ordinal);
        Assert.Contains("target.taskId", outstanding, StringComparison.Ordinal);
        Assert.DoesNotContain("Removed", outstanding, StringComparison.Ordinal);
        Assert.Equal(afterFirst, Files(""));
    }

    [Fact]
    public async Task RetargetedPdf_NoLongerNeedsFollowUpEvenIfExtraFilesRemain()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings(), """{ "id": "nav", "type": "NavigationBar" }""");
        Assert.Single((await MigrateResult()).Todos);

        var settingsPath = $"{PdfTaskFolder}/Settings.json";
        _app.Write(
            settingsPath,
            _app.Read(settingsPath).Replace("defaultDataType", "DefaultDataType", StringComparison.Ordinal)
        );

        // Removing the incompatible component alone leaves the summary on the copied pages.
        _app.Write($"{PdfTaskFolder}/layouts/pdfReceipt.json", Layout("""{ "id": "summary", "type": "Summary2" }"""));
        var outstanding = Assert.Single(await MigrateTodos());
        Assert.DoesNotContain("NavigationBar", outstanding, StringComparison.Ordinal);
        Assert.Contains("summaries", outstanding, StringComparison.Ordinal);

        _app.Write(
            $"{PdfTaskFolder}/layouts/pdfReceipt.json",
            Layout("""{ "id": "summary", "type": "Summary2", "target": { "type": "layoutSet", "taskId": "Task_1" } }""")
        );
        var afterFix = Files("");

        Assert.Empty((await MigrateResult()).Todos);
        Assert.Equal(afterFix, Files(""));
    }

    [Fact]
    public async Task CopyWithoutADataModel_StillNeedsOneAfterStrippingTheFlag()
    {
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(
                """
                    {
                      "appLogic": { "classRef": "Form" },
                      "taskIds": ["Task_1"],
                      "enablePdfCreation": true
                    }
                """
            )
        );
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings(defaultDataType: null));

        Assert.Contains("no data model", Assert.Single(await MigrateTodos()), StringComparison.Ordinal);
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
        Assert.Contains("defaultDataType", Assert.Single(await MigrateTodos()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StandaloneCustomPdf_IsNotACopyJustBecauseItsLayoutWouldBlockRetargeting()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        Assert.Empty((await MigrateResult()).Todos);

        _app.Write($"{PdfTaskFolder}/layouts/pdfReceipt.json", Layout("""{ "id": "nav", "type": "NavigationBar" }"""));
        _app.Write($"{PdfTaskFolder}/layouts/01_Intro.json", Layout("""{ "id": "other", "type": "Heading" }"""));

        Assert.Empty((await MigrateResult()).Todos);
    }

    [Theory]
    [InlineData("Flow_PdfTask_Task_1_to_Task_2", "DifferentFlow")]
    [InlineData("</altinn:taskExtension>", "<altinn:autoPdfTaskIds /></altinn:taskExtension>")]
    public async Task CopiedPages_WithoutAMatchingCustomServiceTask_NeedNoFollowUp(string before, string after)
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings(), """{ "id": "nav", "type": "NavigationBar" }""");
        Assert.Single((await MigrateResult()).Todos);

        const string process = "config/process/process.bpmn";
        Assert.Contains(before, _app.Read(process), StringComparison.Ordinal);
        _app.Write(process, _app.Read(process).Replace(before, after, StringComparison.Ordinal));

        Assert.Empty((await MigrateResult()).Todos);
    }

    [Fact]
    public async Task CopyOfATaskFolderWithPageGroups_ListsNoPages()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(
            DataTaskFolder,
            """
            {
              "pages": {
                "groups": [{ "order": ["01_Intro", "02_Kontaktinformasjon"] }],
                "pdfLayoutName": "pdfReceipt"
              },
              "defaultDataType": "datamodel"
            }
            """,
            """{ "id": "nav", "type": "NavigationBar" }"""
        );

        await MigrateResult();

        Assert.Equal(
            """{"pdfLayoutName":"pdfReceipt","order":[]}""",
            Json($"{PdfTaskFolder}/Settings.json")["pages"]?.ToJsonString()
        );

        // Another task may have held the flag back. The existing copy still needs just one to-do.
        WriteMetadataForTask1();
        var rerun = await MigrateResult();
        Assert.Contains("NavigationBar", Assert.Single(rerun.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SummariesNamingATaskOrThePdfLayout_KeepPointingThere()
    {
        // A summary that already names a task keeps it, and one of a component on the PDF layout itself
        // resolves in the PDF service task's layout set, which has that layout too. A Summary2 without a
        // target summarizes a whole layout set: the task's. Comments are kept.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(
            DataTaskFolder,
            LayoutSettings(),
            """{ "id": "local-group", "type": "Group", "children": ["local-text"] }""",
            """{ "id": "local-text", "type": "Paragraph", "textResourceBindings": { "title": "local.text" } }""",
            "// Summarizes the previous task too.\n"
                + """      { "id": "other-task", "type": "Summary2", "target": { "type": "layoutSet", "taskId": "Task_0" } }""",
            """{ "id": "own-group", "type": "Summary2", "target": { "type": "component", "id": "local-group" } }""",
            """{ "id": "whole-task", "type": "Summary2" }""",
            """{ "id": "legacy-local", "type": "Summary", "componentRef": "local-group", "largeGroup": true, "display": { "hideChangeButton": true } }"""
        );

        var result = await MigrateResult();

        var pdfLayout = Components($"{PdfTaskFolder}/layouts/pdfReceipt.json");
        Assert.Equal(
            """{"type":"layoutSet","taskId":"Task_0"}""",
            ComponentById(pdfLayout, "other-task")["target"]?.ToJsonString()
        );
        Assert.Equal(
            """{"type":"component","id":"local-group"}""",
            ComponentById(pdfLayout, "own-group")["target"]?.ToJsonString()
        );
        Assert.Equal(
            """{"type":"layoutSet","taskId":"Task_1"}""",
            ComponentById(pdfLayout, "whole-task")["target"]?.ToJsonString()
        );
        Assert.Equal(
            """{"id":"legacy-local","type":"Summary2","target":{"type":"component","id":"local-group"}}""",
            ComponentById(pdfLayout, "legacy-local").ToJsonString()
        );
        Assert.Contains(
            "// Summarizes the previous task too.",
            _app.Read($"{PdfTaskFolder}/layouts/pdfReceipt.json"),
            StringComparison.Ordinal
        );
        Assert.Empty(result.Todos);
        Assert.Contains(
            result.Warnings,
            w =>
                w.Contains(
                    "Dropped display, largeGroup, which Summary2 has no counterpart for",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task PdfTaskSettings_UseTheDeclaredModelRegardlessOfPropertyCasing()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(
            DataTaskFolder,
            """{ "pages": { "pdfLayoutName": "pdfReceipt" }, "DefaultDataType": "SecondModel" }"""
        );

        await MigrateResult();

        Assert.Equal("SecondModel", Json($"{PdfTaskFolder}/Settings.json")["defaultDataType"]?.GetValue<string>());
    }

    [Fact]
    public async Task PdfTaskSettings_KeepHideAppNameInPdf_AndTakeTheDataModelFromMetadataWhenMissing()
    {
        // A folder's own hideAppNameInPdf overrides the app's for the PDF it renders, so it moves along. A
        // task folder without defaultDataType gets the task's data model from applicationmetadata.json.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(
            DataTaskFolder,
            """
            {
              "pages": {
                "order": ["01_Intro"],
                "pdfLayoutName": "pdfReceipt",
                "hideAppNameInPdf": ["equals", ["dataModel", "Anonym"], true]
              }
            }
            """
        );

        await MigrateResult();

        var settings = Json($"{PdfTaskFolder}/Settings.json");
        Assert.Equal(
            """["equals",["dataModel","Anonym"],true]""",
            settings["pages"]?["hideAppNameInPdf"]?.ToJsonString()
        );
        Assert.Equal("datamodel", settings["defaultDataType"]?.GetValue<string>());
        Assert.Equal(
            "https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json",
            settings["$schema"]?.GetValue<string>()
        );
    }

    [Fact]
    public async Task PdfLayoutNameWithoutItsLayout_IsSkippedAndFlagKept()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        File.Delete(Path.Combine(_app.Root, "App", DataTaskFolder, "layouts", "pdfReceipt.json"));
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.False(FolderExists(PdfTaskFolder));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(
            result.Warnings,
            w =>
                w.Contains(
                    "names the layout 'pdfReceipt', which App/ui/Task_1/layouts does not have",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(
            result.Todos,
            t => t.Contains("Could not insert the PDF service task", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task PdfTaskFolderHoldingOtherContent_IsSkippedAndLeftAlone()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        _app.Write($"{PdfTaskFolder}/Settings.json", "{}");
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.Equal("{}", _app.Read($"{PdfTaskFolder}/Settings.json"));
        Assert.Single(Files(PdfTaskFolder));
        Assert.Contains("enablePdfCreation", _app.Read("config/applicationmetadata.json"), StringComparison.Ordinal);
        Assert.Contains(
            result.Warnings,
            w => w.Contains("already exists with other content", StringComparison.Ordinal)
        );
        Assert.Contains(
            result.Todos,
            t => t.Contains("Could not insert the PDF service task", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedFolderWrite_IsCompletedByTheNextRun(bool hasLayout)
    {
        // A run that stopped part-way through writing the folder, before writing the process, left some of
        // its files; the next run completes the folder instead of reporting a collision.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        var metadataBefore = _app.Read("config/applicationmetadata.json");
        var processBefore = _app.Read("config/process/process.bpmn");
        var taskFolderBefore = Files(DataTaskFolder);
        await MigrateResult();
        var completeFolder = Files(PdfTaskFolder);

        _app.Write("config/applicationmetadata.json", metadataBefore);
        _app.Write("config/process/process.bpmn", processBefore);
        foreach (var (path, content) in taskFolderBefore)
            _app.WriteBytes($"{DataTaskFolder}/{path}", content);
        var missingFile = hasLayout ? "Settings.json" : "layouts/pdfReceipt.json";
        File.Delete(Path.Join(_app.Root, "App", PdfTaskFolder, missingFile));
        var result = await MigrateResult();

        Assert.Empty(result.Todos);
        Assert.Equal(completeFolder, Files(PdfTaskFolder));
        var change = Assert.Single(result.Findings.Select(f => f.Detail).OfType<PdfLayoutChange>());
        const string original = $"App/{DataTaskFolder}/layouts/pdfReceipt.json";
        const string destination = $"App/{PdfTaskFolder}/layouts/pdfReceipt.json";
        Assert.Equal(
            new LayoutPageTransfer(original, hasLayout ? [original, destination] : [original], [destination]),
            Assert.Single(change.Transfers)
        );
        Assert.False(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
    }

    [Fact]
    public async Task RerunAfterPartialMigration_KeepsThePdfTaskLayoutSetWithoutNewTodos()
    {
        // Task_2's settings are broken on the first run, so the flag is kept while Task_1 is migrated. After
        // the fix, the re-run migrates Task_2 and recognizes Task_1's service task and layout set as done.
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(
                FormDataType("model1", "Task_1", enablePdfCreation: true),
                FormDataType("model2", "Task_2", enablePdfCreation: true)
            )
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                Task("Task_2", "data"),
                EndEvent("EndEvent_1"),
                Flow("Flow_1", "Task_1", "Task_2"),
                Flow("Flow_2", "Task_2", "EndEvent_1")
            )
        );
        WriteTaskUi(DataTaskFolder, LayoutSettings(defaultDataType: "model1"));
        _app.Write("ui/Task_2/Settings.json", "{ not json");

        var first = await MigrateResult();
        var layoutSetAfterFirst = Files(PdfTaskFolder);
        _app.Write("ui/Task_2/Settings.json", LayoutSettings(pdfLayoutName: null, defaultDataType: "model2"));
        var second = await MigrateResult();

        var pending = Assert.Single(first.Findings, f => f.Code == "pdf.insertTasks");
        Assert.Equal("Task_2", Assert.Single(Assert.IsType<PendingPdfTasks>(pending.Detail).TaskIds));
        var failure = Assert.Single(first.Findings, f => f.Code == "pdf.unreadableSettings");
        Assert.Equal(ProcessReadError.InvalidJson, Assert.IsType<ProcessReadFailure>(failure.Detail).Error);
        Assert.Equal("App/ui/Task_2/Settings.json", Assert.Single(failure.Evidence).Path);
        Assert.Contains(first.Todos, t => t.Contains("[Task_2]", StringComparison.Ordinal));
        Assert.Empty(second.Todos);
        Assert.Equal(_pdfTaskLayoutSet, layoutSetAfterFirst.Keys);
        Assert.Equal(layoutSetAfterFirst, Files(PdfTaskFolder));
        Assert.False(HasAutoPdfTaskIds(PdfTaskAfter("Task_1")));
        Assert.True(HasAutoPdfTaskIds(PdfTaskAfter("Task_2")));
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task DataTaskPdfLayoutThatIsAlsoAPage_IsKept()
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        var settings = """
            {
              "pages": {
                "order": ["01_Intro", "pdfReceipt"],
                "pdfLayoutName": "pdfReceipt"
              },
              "defaultDataType": "datamodel"
            }
            """;
        WriteTaskUi(DataTaskFolder, settings);

        var result = await MigrateResult();

        var change = Assert.Single(result.Findings.Select(f => f.Detail).OfType<PdfLayoutChange>());
        const string original = $"App/{DataTaskFolder}/layouts/pdfReceipt.json";
        const string destination = $"App/{PdfTaskFolder}/layouts/pdfReceipt.json";
        Assert.Equal(
            new LayoutPageTransfer(original, [original], [original, destination]),
            Assert.Single(change.Transfers)
        );
        Assert.Equal(_pdfTaskLayoutSet, Files(PdfTaskFolder).Keys);
        Assert.Equal(settings, _app.Read($"{DataTaskFolder}/Settings.json"));
        Assert.Contains("layouts/pdfReceipt.json", Files(DataTaskFolder).Keys);
        Assert.Contains(
            result.Warnings,
            w =>
                w.Contains(
                    "Kept pdfLayoutName and layouts/pdfReceipt.json in App/ui/Task_1, which the PDF no longer uses, "
                        + "since 'pdfReceipt' is one of the task's pages too",
                    StringComparison.Ordinal
                )
        );
    }

    [Theory]
    [InlineData(
        "ui/Task_1/layouts/99_Summary.json",
        """
            {
              "data": {
                "layout": [
                  { "id": "to-receipt", "type": "Paragraph", "textResourceBindings": { "title": ["linkToPage", "Kvittering", "pdfReceipt"] } }
                ]
              }
            }
            """
    )]
    [InlineData(
        "logic/ReceiptPages.cs",
        """internal static class ReceiptPages { public const string Pdf = "pdfReceipt"; }"""
    )]
    public async Task DataTaskPdfLayoutReferredToElsewhere_IsKept(string file, string content)
    {
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        _app.Write(file, content);

        var result = await MigrateResult();

        Assert.Equal(_pdfTaskLayoutSet, Files(PdfTaskFolder).Keys);
        Assert.Equal(LayoutSettings(), _app.Read($"{DataTaskFolder}/Settings.json"));
        Assert.Contains("layouts/pdfReceipt.json", Files(DataTaskFolder).Keys);
        Assert.Contains(
            result.Warnings,
            w => w.Contains($"since App/{file} refers to 'pdfReceipt'", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task DataTaskSettingsThatCannotLoseJustPdfLayoutName_AreKept()
    {
        // pdfLayoutName shares its line with other settings, so it cannot be removed on its own without
        // reformatting the developer's file.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        var settings = """
            { "pages": { "order": ["01_Intro"], "pdfLayoutName": "pdfReceipt" }, "defaultDataType": "datamodel" }
            """;
        WriteTaskUi(DataTaskFolder, settings);

        var result = await MigrateResult();

        Assert.Equal(settings, _app.Read($"{DataTaskFolder}/Settings.json"));
        Assert.Contains("layouts/pdfReceipt.json", Files(DataTaskFolder).Keys);
        Assert.Contains(
            result.Warnings,
            w =>
                w.Contains(
                    "pdfLayoutName cannot be removed from App/ui/Task_1/Settings.json without changing the rest of it",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task DataTaskSettingsWithoutPdfLayoutName_KeepTheirFormatting()
    {
        // pdfLayoutName is the last property of pages here, so the comma before it goes too - and only it:
        // the byte order mark, the CRLF line endings and the trailing newline stay.
        WriteMetadataForTask1();
        WriteDataThenFeedbackProcess();
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        _app.WriteBytes(
            $"{DataTaskFolder}/Settings.json",
            [
                0xEF,
                0xBB,
                0xBF,
                .. System.Text.Encoding.UTF8.GetBytes(LayoutSettings().ReplaceLineEndings("\r\n") + "\r\n"),
            ]
        );

        await MigrateResult();

        Assert.Equal(
            [
                0xEF,
                0xBB,
                0xBF,
                .. System.Text.Encoding.UTF8.GetBytes(
                    LayoutSettings(pdfLayoutName: null).ReplaceLineEndings("\r\n") + "\r\n"
                ),
            ],
            _app.ReadBytes($"{DataTaskFolder}/Settings.json")
        );
    }

    [Fact]
    public async Task ExistingPdfTaskWithoutUiFolder_ForTaskWithCustomPdfLayout_ReportsTodo()
    {
        // A PDF service task already in the process (e.g. from an older upgrade that left the flag in place)
        // is not ours to change, but without a layout set it does not render the custom layout: say so.
        WriteMetadataForTask1();
        _app.Write(
            "config/process/process.bpmn",
            Process(
                Task("Task_1", "data"),
                PdfServiceTask("PdfTask_Task_1"),
                EndEvent("EndEvent_1"),
                Flow("Flow_1", "Task_1", "PdfTask_Task_1"),
                Flow("Flow_2", "PdfTask_Task_1", "EndEvent_1")
            )
        );
        WriteTaskUi(DataTaskFolder, LayoutSettings());
        var processBefore = _app.Read("config/process/process.bpmn");

        var result = await MigrateResult();

        Assert.Equal(processBefore, _app.Read("config/process/process.bpmn"));
        Assert.False(FolderExists(PdfTaskFolder));
        var todo = Assert.Single(result.Todos);
        Assert.Contains("does not render the custom layout 'pdfReceipt'", todo, StringComparison.Ordinal);
        Assert.Contains("App/ui/PdfTask_Task_1 with layouts/pdfReceipt.json", todo, StringComparison.Ordinal);
        Assert.Contains("remove autoPdfTaskIds from 'PdfTask_Task_1'", todo, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "enablePdfCreation",
            _app.Read("config/applicationmetadata.json"),
            StringComparison.Ordinal
        );
    }
}
