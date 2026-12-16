using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ProcessMigrationsTests
{
    private const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\" xmlns:old=\"http://altinn.no\"";

    private static string Process(params string[] tasks) =>
        $"<bpmn:definitions {Namespaces}>\n  <bpmn:process id=\"p\">\n"
        + string.Concat(tasks.Select(task => "    " + task + "\n"))
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    private static string Typed(string id, string type, string element = "task") =>
        $"<bpmn:{element} id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>";

    private static Task<UpgradeRun> Run(string process, params IMigration[] migrations) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Process, process), migrations);

    [Fact]
    public async Task ATaskThatV7ReadAsADataTaskBecomesADataTask()
    {
        var run = await Run(
            Process(
                "<bpmn:task id=\"Task_1\" old:tasktype=\"data\">",
                "  <bpmn:incoming>Flow_1</bpmn:incoming>",
                "</bpmn:task>"
            ),
            new LegacyTaskTypes()
        );

        Assert.Equal(
            Process(
                "<bpmn:task id=\"Task_1\" old:tasktype=\"data\">",
                "  <bpmn:incoming>Flow_1</bpmn:incoming>",
                "  <bpmn:extensionElements>",
                "    <altinn:taskExtension>",
                "      <altinn:taskType>data</altinn:taskType>",
                "    </altinn:taskExtension>",
                "  </bpmn:extensionElements>",
                "</bpmn:task>"
            ),
            run.Text(AppPaths.Process)
        );
        var step = run.Step("app.legacyTaskTypes");
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.legacyDataTaskType", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal([new Evidence(AppPath.Parse(AppPaths.Process), 3, "Task_1")], finding.Evidence);
    }

    [Theory]
    [InlineData("<bpmn:task id=\"Task_1\" />")]
    [InlineData("<bpmn:task id=\"Task_1\" old:tasktype=\"confirmation\" />")]
    [InlineData("<bpmn:serviceTask id=\"Task_1\" old:tasktype=\"data\" />")]
    public async Task ATaskWithoutATypeThatNothingSaysTheTypeOfIsLeftToAPerson(string task)
    {
        var process = Process(Typed("typed", "data"), task);

        var run = await Run(process, new LegacyTaskTypes());

        Assert.Equal(process, run.Text(AppPaths.Process));
        var step = run.Step("app.legacyTaskTypes");
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.untypedTask", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("'Task_1'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATaskWhoseTypeTheAppCarriesOutItselfIsWrittenAsAServiceTask()
    {
        var run = await Run(
            Process(
                Typed("form", "data"),
                Typed("pdf", "pdf"),
                Typed("custom", "ours"),
                Typed("sent", "eFormidling", "serviceTask")
            ),
            new ServiceTaskElements()
        );

        Assert.Equal(
            Process(
                Typed("form", "data"),
                Typed("pdf", "pdf", "serviceTask"),
                Typed("custom", "ours"),
                Typed("sent", "eFormidling", "serviceTask")
            ),
            run.Text(AppPaths.Process)
        );
        var finding = Assert.Single(run.Step("app.serviceTaskElements").Findings);
        Assert.Equal(("process.serviceTaskElement", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Contains("'pdf'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheProcessMigrationsHaveNothingToSayAboutAProcessV9Reads()
    {
        var process = Process(Typed("form", "data"), Typed("pdf", "pdf", "serviceTask"));

        var run = await Run(process, new ProcessTasks(), new LegacyTaskTypes(), new ServiceTaskElements());

        Assert.Equal(process, run.Text(AppPaths.Process));
        Assert.All(run.Steps, step => Assert.Empty(step.Findings));
        Assert.All(
            (await UpgradeRun.Of(TestApp.Empty(), new LegacyTaskTypes(), new ServiceTaskElements())).Steps,
            step => Assert.Empty(step.Findings)
        );
    }

    [Fact]
    public async Task ATaskThatCannotBeReadIsReportedByTheCheckAndLeftAsItIsByTheMigrations()
    {
        var process = Process("<bpmn:task old:tasktype=\"data\" />", Typed("pdf", "pdf"));

        var run = await Run(process, new ProcessTasks(), new LegacyTaskTypes(), new ServiceTaskElements());

        Assert.Equal(
            Process("<bpmn:task old:tasktype=\"data\" />", Typed("pdf", "pdf", "serviceTask")),
            run.Text(AppPaths.Process)
        );
        var check = run.Step("app.processTasks");
        Assert.Equal(StepStatus.Manual, check.Status);
        Assert.Equal("/definitions/process/task[1]/@id", Assert.Single(check.Findings).Evidence[0].Symbol);
        Assert.Empty(run.Step("app.legacyTaskTypes").Findings);
    }

    [Theory]
    [InlineData("<not-closed>", "file.unreadable")]
    [InlineData("<root />", "file.unreadablePart")]
    public async Task AProcessFileThatCannotBeReadBlocksTheMigrations(string process, string code)
    {
        var run = await Run(process, new ProcessTasks(), new LegacyTaskTypes(), new ServiceTaskElements());

        Assert.Equal(code, Assert.Single(run.Step("app.read").Findings).Code);
        Assert.All(
            run.Steps.Where(step => step.Id != "app.read"),
            step => Assert.Equal(StepStatus.Blocked, step.Status)
        );
    }

    [Fact]
    public async Task ASequenceFlowOrGatewayThatCannotBeReadIsReportedByTheProcessCheck()
    {
        var run = await Run(
            Process(
                Typed("Task_Send", "eFormidling", "serviceTask"),
                Typed("Task_Wait", "feedback"),
                "<bpmn:sequenceFlow id=\"f\" targetRef=\"Task_Wait\" />",
                "<bpmn:exclusiveGateway />"
            ),
            new ProcessTasks()
        );

        var step = run.Step("app.processTasks");
        Assert.Equal(
            ["/definitions/process/sequenceFlow[1]/@sourceRef", "/definitions/process/exclusiveGateway[1]/@id"],
            step.Findings.Select(finding => finding.Evidence[0].Symbol)
        );
    }

    [Fact]
    public async Task LegacyTaskTypesLeavesTaskWithTaskTypeAndOldAttributeAlone()
    {
        var process = Process(
            "<bpmn:task id=\"Task_1\" old:tasktype=\"data\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:task>"
        );

        var run = await Run(process, new LegacyTaskTypes());

        Assert.Equal(process, run.Text(AppPaths.Process));
        Assert.Empty(run.Step("app.legacyTaskTypes").Findings);
    }

    [Fact]
    public async Task LegacyTaskTypesInsertsTaskTypeIntoExistingTaskExtensionWithActionsAndIgnoresClosingTagInComment()
    {
        var process = Process(
            "<bpmn:task id=\"Task_Actions\" old:tasktype=\"data\">",
            "  <bpmn:extensionElements>",
            "    <altinn:taskExtension>",
            "      <altinn:actions><altinn:action>write</altinn:action></altinn:actions>",
            "    </altinn:taskExtension>",
            "  </bpmn:extensionElements>",
            "</bpmn:task>",
            "<bpmn:task id=\"Task_Comment\" old:tasktype=\"data\">",
            "  <!-- </bpmn:task> -->",
            "  <bpmn:incoming>Flow_1</bpmn:incoming>",
            "</bpmn:task>"
        );

        var run = await Run(process, new LegacyTaskTypes());

        Assert.Equal(
            Process(
                "<bpmn:task id=\"Task_Actions\" old:tasktype=\"data\">",
                "  <bpmn:extensionElements>",
                "    <altinn:taskExtension>",
                "      <altinn:actions><altinn:action>write</altinn:action></altinn:actions>",
                "      <altinn:taskType>data</altinn:taskType>",
                "    </altinn:taskExtension>",
                "  </bpmn:extensionElements>",
                "</bpmn:task>",
                "<bpmn:task id=\"Task_Comment\" old:tasktype=\"data\">",
                "  <!-- </bpmn:task> -->",
                "  <bpmn:incoming>Flow_1</bpmn:incoming>",
                "  <bpmn:extensionElements>",
                "    <altinn:taskExtension>",
                "      <altinn:taskType>data</altinn:taskType>",
                "    </altinn:taskExtension>",
                "  </bpmn:extensionElements>",
                "</bpmn:task>"
            ),
            run.Text(AppPaths.Process)
        );
        Assert.Equal(
            ["Task_Actions", "Task_Comment"],
            run.Step("app.legacyTaskTypes").Findings.Select(finding => finding.Evidence[0].Symbol)
        );
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("subformPdf")]
    [InlineData("eFormidling")]
    [InlineData("fiksArkiv")]
    public async Task ServiceTaskElementsRewritesEveryBuiltInServiceTaskType(string taskType)
    {
        var run = await Run(Process(Typed("Task_1", "data"), Typed("Task_Send", taskType)), new ServiceTaskElements());

        Assert.Equal(
            Process(Typed("Task_1", "data"), Typed("Task_Send", taskType, "serviceTask")),
            run.Text(AppPaths.Process)
        );
        var finding = Assert.Single(run.Step("app.serviceTaskElements").Findings);
        Assert.Equal("process.serviceTaskElement", finding.Code);
        Assert.Equal("Task_Send", finding.Evidence[0].Symbol);
    }

    [Fact]
    public async Task ServiceTaskElementsKeepsAttributesChildrenDiagramPrefixesAndIgnoresOtherNamespacesAndDeviatingTypes()
    {
        const string template = """
            <?xml version="1.0" encoding="UTF-8"?>
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmn2="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:other="urn:other" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:altinn="http://altinn.no/process" id="Definitions_1">
              <process id="Process_1">
                <ELEMENT   id="Task_Send"
                    name="Send" custom:flag="x" xmlns:custom="urn:custom" >
                  <documentation>Sender &lt;bpmn:task&gt; videre</documentation>
                  <!-- </task> -->
                  <extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>eFormidling</altinn:taskType>
                    </altinn:taskExtension>
                  </extensionElements>
                </ELEMENT  ><bpmn2:ELEMENT id="Task_B"><bpmn2:extensionElements><altinn:taskExtension><altinn:taskType>fiksArkiv</altinn:taskType></altinn:taskExtension></bpmn2:extensionElements></bpmn2:ELEMENT>
                <other:task id="Other"><extensionElements><altinn:taskExtension><altinn:taskType>pdf</altinn:taskType></altinn:taskExtension></extensionElements></other:task>
                <task id="Case"><extensionElements><altinn:taskExtension><altinn:taskType>EFormidling</altinn:taskType></altinn:taskExtension></extensionElements></task>
                <task id="Padded"><extensionElements><altinn:taskExtension><altinn:taskType> pdf </altinn:taskType></altinn:taskExtension></extensionElements></task>
                <task id="Sign"><extensionElements><altinn:taskExtension><altinn:taskType>signing</altinn:taskType></altinn:taskExtension></extensionElements></task>
              </process>
              <bpmndi:BPMNDiagram id="BPMNDiagram_1">
                <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1">
                  <bpmndi:BPMNShape id="Task_Send_di" bpmnElement="Task_Send">
                    <dc:Bounds x="370" y="77" width="100" height="80" />
                  </bpmndi:BPMNShape>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </definitions>
            """;

        var run = await Run(template.Replace("ELEMENT", "task", StringComparison.Ordinal), new ServiceTaskElements());

        Assert.Equal(template.Replace("ELEMENT", "serviceTask", StringComparison.Ordinal), run.Text(AppPaths.Process));
        Assert.Equal(
            ["Task_Send", "Task_B"],
            run.Step("app.serviceTaskElements").Findings.Select(finding => finding.Evidence[0].Symbol)
        );
    }

    [Fact]
    public async Task ServiceTaskElementsPreservesByteOrderMarkLineEndingsAndTabs()
    {
        var before = Process(Typed("Task_1", "data"), Typed("Task_Send", "eFormidling"))
            .Replace("  ", "\t", StringComparison.Ordinal)
            .Replace("\n", "\r\n", StringComparison.Ordinal);
        var expected = Process(Typed("Task_1", "data"), Typed("Task_Send", "eFormidling", "serviceTask"))
            .Replace("  ", "\t", StringComparison.Ordinal)
            .Replace("\n", "\r\n", StringComparison.Ordinal);
        byte[] bom = [0xEF, 0xBB, 0xBF];
        var app = TestApp.Empty().WithFile(AppPaths.Process, [.. bom, .. System.Text.Encoding.UTF8.GetBytes(before)]);

        var run = await UpgradeRun.Of(app, new ServiceTaskElements());

        var after = run.Result.Find(AppPath.Parse(AppPaths.Process))?.Content.Bytes.ToArray() ?? [];
        Assert.Equal(bom, after[..3]);
        Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(after[3..]));
    }

    [Fact]
    public async Task InvalidUtf8InProcessBlocksProcessMigrations()
    {
        var app = TestApp.Empty().WithFile(AppPaths.Process, [0x3C, 0x61, 0xFF, 0x2F, 0x3E]);

        var run = await UpgradeRun.Of(app, new LegacyTaskTypes(), new ServiceTaskElements());

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step("app.legacyTaskTypes").Status);
        Assert.Equal(StepStatus.Blocked, run.Step("app.serviceTaskElements").Status);
    }

    [Fact]
    public async Task LaterProcessMigrationsSeeTheChangedTaskAsAServiceTask()
    {
        var process = Process(
            "<bpmn:startEvent id=\"Start\" />",
            Typed("Task_1", "data"),
            Typed("Task_Arkiv", "fiksArkiv"),
            Typed("Task_Wait", "feedback"),
            "<bpmn:endEvent id=\"End\" />",
            "<bpmn:sequenceFlow id=\"f1\" sourceRef=\"Start\" targetRef=\"Task_1\" />",
            "<bpmn:sequenceFlow id=\"f2\" sourceRef=\"Task_1\" targetRef=\"Task_Arkiv\" />",
            "<bpmn:sequenceFlow id=\"f3\" sourceRef=\"Task_Arkiv\" targetRef=\"Task_Wait\" />",
            "<bpmn:sequenceFlow id=\"f4\" sourceRef=\"Task_Wait\" targetRef=\"End\" />"
        );

        var run = await Run(
            process,
            new ServiceTaskElements(),
            new FiksArkivSettings(),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Contains("<bpmn:serviceTask id=\"Task_Arkiv\"", run.Text(AppPaths.Process), StringComparison.Ordinal);
        Assert.Single(run.Step("app.serviceTaskElements").Findings);
        Assert.Contains(
            run.Step("app.fiksArkivSettings").Findings,
            finding => finding.Message.Contains("'Task_Arkiv'", StringComparison.Ordinal)
        );
        Assert.Contains(
            run.Step("app.feedbackTasksBehindServiceTasks").Findings,
            finding => finding.Code == "process.removeReceiptWait"
        );
    }
}
