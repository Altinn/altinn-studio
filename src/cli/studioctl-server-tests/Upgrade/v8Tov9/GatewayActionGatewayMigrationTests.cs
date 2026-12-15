using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessRewiring;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class GatewayActionGatewayMigrationTests : IDisposable
{
    private const string ProcessPath = "config/process/process.bpmn";
    private const string Reject = """["equals",["gatewayAction"],"reject"]""";
    private const string NotReject = """["notEquals",["gatewayAction"],"reject"]""";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    /// <summary>
    /// Writes the process with \n line breaks. The fixtures are raw strings, which take the line breaks of this file's
    /// checkout, joined with \n.
    /// </summary>
    private void WriteProcess(string process) => _app.Write(ProcessPath, process.ReplaceLineEndings("\n"));

    /// <summary>Asserts that the process is <paramref name="expected"/>, with \n line breaks as written.</summary>
    private void AssertProcess(string expected)
    {
        var actual = _app.Read(ProcessPath);
        Assert.DoesNotContain('\r', actual);
        Assert.Equal(expected.ReplaceLineEndings("\n"), actual);
    }

    private Task<MigrationResult> Migrate() =>
        System.Threading.Tasks.Task.FromResult(TempAppFolder.Apply(GatewayActionGatewayMigration.Plan(_app.Root)));

    [Theory]
    [InlineData("pdf")]
    [InlineData("subformPdf")]
    [InlineData("eFormidling")]
    public async Task RemovesARejectGatewayAfterAServiceTaskWithoutAction(string taskType)
    {
        WriteProcess(
            Process(
                StartEvent("Start"),
                Task("Task_1", "data"),
                ServiceTask("Task_Send", taskType),
                Gateway("Gateway_1"),
                EndEvent("End"),
                Flow("f0", "Start", "Task_1"),
                Flow("f1", "Task_1", "Task_Send"),
                Flow("f2", "Task_Send", "Gateway_1"),
                ConditionalFlow("f3", "Gateway_1", "Task_1", Reject),
                ConditionalFlow("f4", "Gateway_1", "End", NotReject)
            )
        );

        var result = await Migrate();

        AssertProcess(
            Process(
                StartEvent("Start"),
                Task("Task_1", "data"),
                ServiceTask("Task_Send", taskType),
                EndEvent("End"),
                Flow("f0", "Start", "Task_1"),
                Flow("f1", "Task_1", "Task_Send"),
                Flow("f2", "Task_Send", "End")
            )
        );
        Assert.Equal(
            [
                $"Removed the exclusive gateway 'Gateway_1' after the {taskType} service task 'Task_Send' in "
                    + "config/process/process.bpmn, and its 'reject' branch to 'Task_1'. The service task now leads "
                    + "straight to 'End'. In v8 the 'reject' branch let a user leave a failed service task; in v9 a "
                    + "failed service task is retried instead, and the app does not build with the gateway "
                    + "(ALTINNAPP1030).",
            ],
            result.Warnings
        );
        Assert.False(result.RequiresManualFollowUp);
    }

    [Fact]
    public async Task TakesTheBranchWithoutAConditionOrTheDefault()
    {
        WriteProcess(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Pdf_1", "pdf"),
                """    <bpmn:exclusiveGateway id="Gateway_1" default="f4" />""",
                ServiceTask("Pdf_2", "pdf"),
                Gateway("Gateway_2"),
                EndEvent("End"),
                Flow("f1", "Task_1", "Pdf_1"),
                Flow("f2", "Pdf_1", "Gateway_1"),
                ConditionalFlow("f3", "Gateway_1", "Task_1", Reject),
                ConditionalFlow("f4", "Gateway_1", "Pdf_2", """["equals",["dataModel","x"],1]"""),
                Flow("f5", "Pdf_2", "Gateway_2"),
                ConditionalFlow("f6", "Gateway_2", "Task_1", Reject),
                Flow("f7", "Gateway_2", "End")
            )
        );

        var result = await Migrate();

        AssertProcess(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Pdf_1", "pdf"),
                ServiceTask("Pdf_2", "pdf"),
                EndEvent("End"),
                Flow("f1", "Task_1", "Pdf_1"),
                Flow("f2", "Pdf_1", "Pdf_2"),
                Flow("f5", "Pdf_2", "End")
            )
        );
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public async Task RemovesAGatewayThatRemovingTheOneBeforeItPutsRightAfterTheTask()
    {
        WriteProcess(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Pdf_1", "pdf"),
                Gateway("Gateway_1"),
                Gateway("Gateway_2"),
                EndEvent("End"),
                Flow("f1", "Task_1", "Pdf_1"),
                Flow("f2", "Pdf_1", "Gateway_1"),
                ConditionalFlow("f3", "Gateway_1", "Task_1", Reject),
                ConditionalFlow("f4", "Gateway_1", "Gateway_2", NotReject),
                ConditionalFlow("f5", "Gateway_2", "Task_1", Reject),
                ConditionalFlow("f6", "Gateway_2", "End", NotReject)
            )
        );

        await Migrate();

        AssertProcess(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Pdf_1", "pdf"),
                EndEvent("End"),
                Flow("f1", "Task_1", "Pdf_1"),
                Flow("f2", "Pdf_1", "End")
            )
        );
    }

    [Fact]
    public async Task RemovesAGatewayOnceRemovingAnotherLeavesItOneWayIn()
    {
        WriteProcess(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Pdf_A", "pdf"),
                Gateway("Gateway_G"),
                ServiceTask("Pdf_B", "pdf"),
                Gateway("Gateway_H"),
                EndEvent("End"),
                Flow("f1", "Task_1", "Pdf_A"),
                Flow("f2", "Pdf_A", "Gateway_G"),
                ConditionalFlow("f3", "Gateway_G", "Task_1", Reject),
                ConditionalFlow("f4", "Gateway_G", "Pdf_B", NotReject),
                Flow("f5", "Pdf_B", "Gateway_H"),
                ConditionalFlow("f6", "Gateway_H", "Gateway_G", Reject),
                ConditionalFlow("f7", "Gateway_H", "End", NotReject)
            )
        );

        var result = await Migrate();

        AssertProcess(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Pdf_A", "pdf"),
                ServiceTask("Pdf_B", "pdf"),
                EndEvent("End"),
                Flow("f1", "Task_1", "Pdf_A"),
                Flow("f2", "Pdf_A", "Pdf_B"),
                Flow("f5", "Pdf_B", "End")
            )
        );
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task ReadsAGatewayActionWithSpacesAroundItsName()
    {
        WriteProcess(
            Process(
                ServiceTask("Pdf_1", "pdf"),
                Gateway("Gateway_1"),
                Task("Task_1", "data"),
                EndEvent("End"),
                Flow("f1", "Pdf_1", "Gateway_1"),
                ConditionalFlow("f2", "Gateway_1", "Task_1", """["equals",[" gatewayAction "],"reject"]"""),
                ConditionalFlow("f3", "Gateway_1", "End", """["notEquals",["gatewayAction "],"reject"]""")
            )
        );

        await Migrate();

        AssertProcess(
            Process(ServiceTask("Pdf_1", "pdf"), Task("Task_1", "data"), EndEvent("End"), Flow("f1", "Pdf_1", "End"))
        );
    }

    [Fact]
    public async Task SetsTheTargetRefAttributeNotTextThatNamesIt()
    {
        WriteProcess(
            Process(
                ServiceTask("Pdf_1", "pdf"),
                Gateway("Gateway_1"),
                Task("Task_1", "data"),
                EndEvent("End"),
                """    <bpmn:sequenceFlow id="f1" name="was targetRef='Gateway_1'" sourceRef="Pdf_1" targetRef="Gateway_1" />""",
                ConditionalFlow("f2", "Gateway_1", "Task_1", Reject),
                ConditionalFlow("f3", "Gateway_1", "End", NotReject)
            )
        );

        await Migrate();

        AssertProcess(
            Process(
                ServiceTask("Pdf_1", "pdf"),
                Task("Task_1", "data"),
                EndEvent("End"),
                """    <bpmn:sequenceFlow id="f1" name="was targetRef='Gateway_1'" sourceRef="Pdf_1" targetRef="End" />"""
            )
        );
    }

    [Fact]
    public async Task RemovesAGatewayAfterAPdfTaskNamedForATaskItDoesNotFollow()
    {
        WriteProcess(
            Process(
                StartEvent("Start"),
                Task("Review", "data"),
                Task("Task_1", "data"),
                PdfServiceTask("PdfTask_Review"),
                Gateway("Gateway_1"),
                EndEvent("End"),
                Flow("f0", "Start", "Task_1"),
                Flow("f1", "Task_1", "PdfTask_Review"),
                Flow("f2", "PdfTask_Review", "Gateway_1"),
                ConditionalFlow("f3", "Gateway_1", "Task_1", Reject),
                ConditionalFlow("f4", "Gateway_1", "Review", NotReject),
                Flow("f5", "Review", "End")
            )
        );

        var result = await Migrate();

        Assert.StartsWith(
            "Removed the exclusive gateway 'Gateway_1'",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task KeepsAGatewayAfterAnEFormidlingTaskTheUpgradeInsertedAfterItsPdfTask()
    {
        var process = Process(
            StartEvent("Start"),
            Task("Task_1", "data"),
            Task("Task_2", "confirmation"),
            PdfServiceTask("PdfTask_Task_2", "Task_2"),
            ServiceTask("EFormidlingTask_Task_2", "eFormidling"),
            Gateway("Gateway_1"),
            EndEvent("End"),
            Flow("f0", "Start", "Task_1"),
            Flow("f1", "Task_1", "Task_2"),
            Flow("f2", "Task_2", "PdfTask_Task_2"),
            Flow("f3", "PdfTask_Task_2", "EFormidlingTask_Task_2"),
            Flow("f4", "EFormidlingTask_Task_2", "Gateway_1"),
            ConditionalFlow("f5", "Gateway_1", "Task_1", Reject),
            ConditionalFlow("f6", "Gateway_1", "End", NotReject)
        );
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.StartsWith(
            "The exclusive gateway 'Gateway_1' routes on [\"gatewayAction\"] right after the eFormidling service "
                + "task 'EFormidlingTask_Task_2', which the upgrade inserted after 'Task_2'.",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesAGatewayThatAnAssociationNames()
    {
        var process = Process(
            StartEvent("Start"),
            Task("Task_1", "data"),
            ServiceTask("Task_Send", "pdf"),
            Gateway("Gateway_1"),
            EndEvent("End"),
            "    <bpmn:textAnnotation id=\"Note\" />",
            "    <bpmn:association id=\"Association_1\" sourceRef=\"Gateway_1\" targetRef=\"Note\" />",
            Flow("f0", "Start", "Task_1"),
            Flow("f1", "Task_1", "Task_Send"),
            Flow("f2", "Task_Send", "Gateway_1"),
            ConditionalFlow("f3", "Gateway_1", "Task_1", Reject),
            ConditionalFlow("f4", "Gateway_1", "End", NotReject)
        );
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Empty(result.Warnings);
        Assert.Contains("'Gateway_1'", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task JoinsAnEdgeWhoseWaypointsUseAnotherPrefix()
    {
        var before = """
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" xmlns:altinn="http://altinn.no/process" id="Definitions_1">
              <bpmn:process id="Process_1" isExecutable="false">
                <bpmn:task id="Task_1">
                  <bpmn:extensionElements>
                      <altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:serviceTask id="Task_Pdf">
                  <bpmn:extensionElements>
                      <altinn:taskExtension><altinn:taskType>pdf</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
                <bpmn:endEvent id="End" />
                <bpmn:exclusiveGateway id="Gateway_1" />
                <bpmn:sequenceFlow id="Flow_ToPdf" sourceRef="Task_1" targetRef="Task_Pdf" />
                <bpmn:sequenceFlow id="Flow_ToGateway" sourceRef="Task_Pdf" targetRef="Gateway_1" />
                <bpmn:sequenceFlow id="Flow_Back" sourceRef="Gateway_1" targetRef="Task_1">
                  <bpmn:conditionExpression xsi:type="bpmn:tFormalExpression">["equals",["gatewayAction"],"reject"]</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
                <bpmn:sequenceFlow id="Flow_ToEnd" sourceRef="Gateway_1" targetRef="End">
                  <bpmn:conditionExpression xsi:type="bpmn:tFormalExpression">["notEquals",["gatewayAction"],"reject"]</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
              </bpmn:process>
              <bpmndi:BPMNDiagram id="BPMNDiagram_1">
                <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1">
                  <bpmndi:BPMNEdge id="Flow_ToGateway_di" bpmnElement="Flow_ToGateway">
                    <di:waypoint x="400" y="120" />
                    <di:waypoint x="475" y="120" />
                  </bpmndi:BPMNEdge>
                  <bpmndi:BPMNEdge id="Flow_ToEnd_di" bpmnElement="Flow_ToEnd" xmlns:w="http://www.omg.org/spec/DD/20100524/DI">
                    <w:waypoint x="525" y="120" />
                    <w:waypoint x="600" y="120" />
                  </bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn:definitions>

            """;
        _app.Write(ProcessPath, before.ReplaceLineEndings("\n"));

        var result = await Migrate();

        Assert.StartsWith(
            "Removed the exclusive gateway 'Gateway_1'",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
        Assert.Contains(
            """
                    <di:waypoint x="400" y="120" />
                    <di:waypoint x="600" y="120" />
                  </bpmndi:BPMNEdge>
            """.ReplaceLineEndings("\n"),
            _app.Read(ProcessPath),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task KeepsTheFileAsWrittenAndJoinsTheDiagramEdges()
    {
        var before = """
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" xmlns:altinn="http://altinn.no/process" id="Definitions_1">
              <bpmn:process id="Process_1" isExecutable="false">
                <bpmn:task id="Task_1">
                  <bpmn:extensionElements>
                      <altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                  <bpmn:incoming>Flow_Back</bpmn:incoming>
                  <bpmn:outgoing>Flow_ToPdf</bpmn:outgoing>
                </bpmn:task>
                <bpmn:serviceTask id="Task_Pdf">
                  <bpmn:extensionElements>
                      <altinn:taskExtension><altinn:taskType>pdf</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                  <bpmn:incoming>Flow_ToPdf</bpmn:incoming>
                  <bpmn:outgoing>Flow_ToGateway</bpmn:outgoing>
                </bpmn:serviceTask>
                <bpmn:endEvent id="End">
                  <bpmn:incoming>Flow_ToEnd</bpmn:incoming>
                </bpmn:endEvent>
                <bpmn:exclusiveGateway id="Gateway_1">
                  <bpmn:incoming>Flow_ToGateway</bpmn:incoming>
                  <bpmn:outgoing>Flow_Back</bpmn:outgoing>
                  <bpmn:outgoing>Flow_ToEnd</bpmn:outgoing>
                </bpmn:exclusiveGateway>
                <bpmn:sequenceFlow id="Flow_ToPdf" sourceRef="Task_1" targetRef="Task_Pdf" />
                <bpmn:sequenceFlow id="Flow_ToGateway" sourceRef="Task_Pdf" targetRef="Gateway_1" />
                <bpmn:sequenceFlow id="Flow_Back" sourceRef="Gateway_1" targetRef="Task_1">
                  <bpmn:conditionExpression xsi:type="bpmn:tFormalExpression">["equals",["gatewayAction"],"reject"]
                        </bpmn:conditionExpression>
                </bpmn:sequenceFlow>
                <bpmn:sequenceFlow id="Flow_ToEnd" sourceRef="Gateway_1" targetRef="End">
                  <bpmn:conditionExpression xsi:type="bpmn:tFormalExpression">["notEquals",["gatewayAction"],"reject"]</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
              </bpmn:process>
              <bpmndi:BPMNDiagram id="BPMNDiagram_1">
                <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1">
                  <bpmndi:BPMNShape id="Task_Pdf_di" bpmnElement="Task_Pdf">
                    <dc:Bounds x="300" y="80" width="100" height="80" />
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNShape id="Gateway_1_di" bpmnElement="Gateway_1" isMarkerVisible="true">
                    <dc:Bounds x="475" y="95" width="50" height="50" />
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNEdge id="Flow_ToGateway_di" bpmnElement="Flow_ToGateway">
                    <di:waypoint x="400" y="120" />
                    <di:waypoint x="475" y="120" />
                  </bpmndi:BPMNEdge>
                  <bpmndi:BPMNEdge id="Flow_Back_di" bpmnElement="Flow_Back">
                    <di:waypoint x="500" y="145" />
                    <di:waypoint x="500" y="250" />
                    <di:waypoint x="150" y="250" />
                  </bpmndi:BPMNEdge>
                  <bpmndi:BPMNEdge id="Flow_ToEnd_di" bpmnElement="Flow_ToEnd">
                    <di:waypoint x="525" y="120" />
                    <di:waypoint x="560" y="120" />
                    <di:waypoint x="560" y="200" />
                    <di:waypoint x="600" y="200" />
                    <bpmndi:BPMNLabel>
                      <dc:Bounds x="530" y="100" width="20" height="14" />
                    </bpmndi:BPMNLabel>
                  </bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn:definitions>

            """;
        var after = """
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" xmlns:altinn="http://altinn.no/process" id="Definitions_1">
              <bpmn:process id="Process_1" isExecutable="false">
                <bpmn:task id="Task_1">
                  <bpmn:extensionElements>
                      <altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                  <bpmn:outgoing>Flow_ToPdf</bpmn:outgoing>
                </bpmn:task>
                <bpmn:serviceTask id="Task_Pdf">
                  <bpmn:extensionElements>
                      <altinn:taskExtension><altinn:taskType>pdf</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                  <bpmn:incoming>Flow_ToPdf</bpmn:incoming>
                  <bpmn:outgoing>Flow_ToGateway</bpmn:outgoing>
                </bpmn:serviceTask>
                <bpmn:endEvent id="End">
                  <bpmn:incoming>Flow_ToGateway</bpmn:incoming>
                </bpmn:endEvent>
                <bpmn:sequenceFlow id="Flow_ToPdf" sourceRef="Task_1" targetRef="Task_Pdf" />
                <bpmn:sequenceFlow id="Flow_ToGateway" sourceRef="Task_Pdf" targetRef="End" />
              </bpmn:process>
              <bpmndi:BPMNDiagram id="BPMNDiagram_1">
                <bpmndi:BPMNPlane id="BPMNPlane_1" bpmnElement="Process_1">
                  <bpmndi:BPMNShape id="Task_Pdf_di" bpmnElement="Task_Pdf">
                    <dc:Bounds x="300" y="80" width="100" height="80" />
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNEdge id="Flow_ToGateway_di" bpmnElement="Flow_ToGateway">
                    <di:waypoint x="400" y="120" />
                    <di:waypoint x="560" y="120" />
                    <di:waypoint x="560" y="200" />
                    <di:waypoint x="600" y="200" />
                  </bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn:definitions>

            """;
        _app.Write(ProcessPath, before.ReplaceLineEndings("\r\n"));

        var result = await Migrate();

        Assert.Equal(after.ReplaceLineEndings("\r\n"), _app.Read(ProcessPath));
        Assert.EndsWith(
            " Nothing leads to 'Task_1' any more: remove it if it was only there for that branch.",
            Assert.Single(result.Warnings)
        );
    }

    [Fact]
    public async Task ChangesNothingButTheRemovedGateway()
    {
        var kept = """
            <?xml version='1.0' encoding='UTF-8'?>
            <bpmn:definitions
                xmlns:bpmn='http://www.omg.org/spec/BPMN/20100524/MODEL'
                xmlns:altinn="http://altinn.no/process"
                id="Definitions_1">
              <bpmn:process id="Process_1" isExecutable="false">
                <bpmn:task id='Task_1' name="Fyll ut&#10;skjema">
                  <bpmn:extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></bpmn:extensionElements>
                  <bpmn:documentation>&quot;Skjema&quot; &amp; vedlegg</bpmn:documentation>
                  <bpmn:outgoing>Flow_ToPdf</bpmn:outgoing>
                </bpmn:task>
                <bpmn:serviceTask id="Task_Pdf">
                  <bpmn:extensionElements><altinn:taskExtension><altinn:taskType>pdf</altinn:taskType></altinn:taskExtension></bpmn:extensionElements>
                  <bpmn:outgoing>Flow_ToGateway</bpmn:outgoing>
                </bpmn:serviceTask>
                <bpmn:endEvent id="End"/>
            """;
        var gateway = """
                <bpmn:exclusiveGateway id="Gateway_1"/>
                <bpmn:sequenceFlow id="Flow_Back" sourceRef="Gateway_1" targetRef="Task_1">
                  <bpmn:conditionExpression>["equals",["gatewayAction"],"reject"]</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
                <bpmn:sequenceFlow id="Flow_ToEnd" sourceRef="Gateway_1" targetRef="End">
                  <bpmn:conditionExpression>["notEquals",["gatewayAction"],"reject"]</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
            """;
        string Rest(string target) =>
            $"""
                    <bpmn:sequenceFlow id='Flow_ToPdf' sourceRef='Task_1' targetRef='Task_Pdf'/>
                    <bpmn:sequenceFlow id="Flow_ToGateway"
                      sourceRef="Task_Pdf"	targetRef='{target}' />
                  </bpmn:process>
                </bpmn:definitions>
                <!-- Laget i Altinn Studio -->
                """;
        WriteProcess(kept + "\n" + gateway + "\n" + Rest("Gateway_1"));

        await Migrate();

        AssertProcess(kept + "\n" + Rest("End"));
    }

    [Fact]
    public async Task LeavesAGatewayWithMoreBranchesAndNamesIt()
    {
        var process = Process(
            Task("Task_1", "data"),
            ServiceTask("Task_Send", "eFormidling"),
            Gateway("Gateway_1"),
            EndEvent("End"),
            EndEvent("End_2"),
            Flow("f1", "Task_1", "Task_Send"),
            Flow("f2", "Task_Send", "Gateway_1"),
            ConditionalFlow("f3", "Gateway_1", "Task_1", Reject),
            ConditionalFlow("f4", "Gateway_1", "End", """["equals",["gatewayAction"],"confirm"]"""),
            ConditionalFlow("f5", "Gateway_1", "End_2", NotReject)
        );
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Equal(
            [
                "The exclusive gateway 'Gateway_1' routes on [\"gatewayAction\"] right after the eFormidling service "
                    + "task 'Task_Send'. In v9 that task ends with no action, so [\"gatewayAction\"] is always null "
                    + "there, and the app does not build (ALTINNAPP1030). The upgrade removes such a gateway only when "
                    + "it has a 'reject' branch and one other branch. Move the service task onto the branch that "
                    + "needs it, or remove the gateway if it only took the user back from a failed service task.",
            ],
            result.Todos
        );
    }

    [Theory]
    [InlineData("fiksArkiv")]
    [InlineData("myCustomTask")]
    public async Task LeavesAGatewayAfterATaskThatCanEndWithAnAction(string taskType)
    {
        var process = Process(
            Task("Task_1", "data"),
            ServiceTask("Task_Send", taskType),
            Gateway("Gateway_1"),
            EndEvent("End"),
            Flow("f1", "Task_1", "Task_Send"),
            Flow("f2", "Task_Send", "Gateway_1"),
            ConditionalFlow("f3", "Gateway_1", "Task_1", Reject),
            ConditionalFlow("f4", "Gateway_1", "End", NotReject)
        );
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public async Task LeavesAGatewayThatDoesNotRouteOnTheAction()
    {
        var process = Process(
            ServiceTask("Pdf_1", "pdf"),
            Gateway("Gateway_1"),
            EndEvent("End"),
            EndEvent("End_2"),
            Flow("f1", "Pdf_1", "Gateway_1"),
            ConditionalFlow("f2", "Gateway_1", "End", """["equals",["dataModel","x"],1]"""),
            Flow("f3", "Gateway_1", "End_2")
        );
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Empty(result.Messages);
    }
}
