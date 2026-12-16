using System.Xml.Linq;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V7ToV8;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ProcessExtensionsTests
{
    private static readonly XNamespace _bpmn = FormsProcess.BpmnNamespace;
    private static readonly XNamespace _altinn = FormsProcess.AltinnNamespace;
    private const string ReturnFlow =
        """<sequenceFlow id="back" sourceRef="g" targetRef="t" altinn:flowtype="AbandonCurrentReturnToNext"/>""";

    private static Task<UpgradeRun> Run(string body, string ns = "http://altinn.no") =>
        UpgradeRun.Of(
            TestApp
                .Empty()
                .WithFile(
                    AppPaths.Process,
                    $"""
                    <definitions xmlns="{_bpmn}" xmlns:altinn="{ns}"><process>{body}</process></definitions>
                    """
                ),
            new ProcessExtensions()
        );

    [Fact]
    public async Task MovesOrdinaryTasksAndRemovesOtherFlowTypes()
    {
        var run = await Run(
            """
            <task id="t" altinn:tasktype="data"><outgoing>f</outgoing></task>
            <sequenceFlow id="f" sourceRef="t" targetRef="x" altinn:flowtype="other"/>
            """
        );
        var root = XElement.Parse(run.Text(AppPaths.Process));
        Assert.Equal(_altinn, root.GetNamespaceOfPrefix("altinn"));
        Assert.Equal("data", Assert.Single(root.Descendants(_altinn + "taskType")).Value);
        Assert.Equal("f", Assert.Single(root.Descendants(_bpmn + "outgoing")).Value);
        Assert.DoesNotContain("tasktype", run.Text(AppPaths.Process));
        Assert.DoesNotContain("flowtype", run.Text(AppPaths.Process));
        Assert.All(run.Findings, f => Assert.Equal(FindingKind.Changed, f.Kind));
    }

    [Theory]
    [InlineData("", "http://altinn.no")]
    [InlineData("", FormsProcess.AltinnNamespace)]
    [InlineData("<altinn:action>confirm</altinn:action>", FormsProcess.AltinnNamespace)]
    public async Task ReusesTheExtensionAndAddsConfirmOnlyOnce(string confirm, string ns)
    {
        var run = await Run(
            $"""
            <task id="t" altinn:tasktype="confirmation"><extensionElements><altinn:taskExtension>
            <altinn:taskType>confirmation</altinn:taskType>
            <altinn:actions><altinn:action>reject</altinn:action>{confirm}</altinn:actions>
            </altinn:taskExtension></extensionElements></task>
            """,
            ns
        );
        var root = XElement.Parse(run.Text(AppPaths.Process));
        Assert.Equal(confirm.Length == 0, run.Findings.Any(f => f.Code == "process.taskAction"));
        Assert.Single(root.Descendants(_bpmn + "extensionElements"));
        Assert.Single(root.Descendants(_altinn + "taskExtension"));
        Assert.Single(root.Descendants(_altinn + "taskType"));
        Assert.Equal(["reject", "confirm"], root.Descendants(_altinn + "action").Select(a => a.Value));
    }

    [Fact]
    public async Task TracesGatewayChainEvenWhenTheFlowComesFirst()
    {
        var run = await Run(
            ReturnFlow
                + """
                <exclusiveGateway id="g"><incoming>second</incoming></exclusiveGateway>
                <sequenceFlow id="second" sourceRef="first" targetRef="g"/>
                <exclusiveGateway id="first"><incoming>in</incoming></exclusiveGateway>
                <sequenceFlow id="in" sourceRef="t" targetRef="first"/>
                <task id="t" altinn:tasktype="confirmation"/>
                """
        );
        var root = XElement.Parse(run.Text(AppPaths.Process));
        Assert.Equal("back", Assert.Single(root.Descendants().Attributes("default")).Value);
        Assert.Equal(["confirm", "reject"], root.Descendants(_altinn + "action").Select(a => a.Value));
        Assert.Equal(
            """["equals", ["gatewayAction"],"reject"]""",
            Assert.Single(root.Descendants(_bpmn + "conditionExpression")).Value
        );
        Assert.Equal("process.checkReject", Assert.Single(run.Findings, f => f.Kind == FindingKind.Warning).Code);
    }

    [Fact]
    public async Task PreservesAnExistingDefaultAndReplacesTheCondition()
    {
        var run = await Run(
            """
            <exclusiveGateway id="g" default="next"><incoming>in</incoming></exclusiveGateway>
            <sequenceFlow id="in" sourceRef="t" targetRef="g"/>
            <task id="t"/>
            <sequenceFlow id="back" sourceRef="g" targetRef="t" altinn:flowtype="AbandonCurrentReturnToNext"><conditionExpression>previous</conditionExpression></sequenceFlow>
            """
        );
        Assert.Contains("default=\"next\"", run.Text(AppPaths.Process));
        Assert.DoesNotContain("previous", run.Text(AppPaths.Process));
        Assert.Equal(
            ["process.existingDefault", "process.checkReject"],
            run.Findings.Where(f => f.Kind == FindingKind.Warning).Select(f => f.Code)
        );
    }

    [Theory]
    [InlineData("""<exclusiveGateway id="g"/>""")]
    [InlineData("""<exclusiveGateway id="g"><incoming>back</incoming></exclusiveGateway>""")]
    [InlineData("""<exclusiveGateway id="g"><incoming>a</incoming><incoming>b</incoming></exclusiveGateway>""")]
    [InlineData("""<startEvent id="g"/>""")]
    public async Task FailsWhenThereIsNoSingleSourceTask(string body)
    {
        var run = await Run(body + ReturnFlow);
        Assert.Equal(StepStatus.Failed, run.Step("app.process").Status);
        Assert.Contains(run.Findings, f => f.Code == "process.unknownSource");
    }

    [Theory]
    [InlineData("""<sequenceFlow sourceRef="a" targetRef="b"/>""")]
    [InlineData("""<sequenceFlow id="f" targetRef="b"/>""")]
    [InlineData("""<sequenceFlow id="f" sourceRef="a"/>""")]
    public async Task RequiresFlowIdentifiersAndReferences(string flow)
    {
        var run = await Run(flow);
        Assert.Equal(StepStatus.Failed, run.Step("app.process").Status);
    }

    [Fact]
    public async Task LeavesV8TasksAlone()
    {
        var run = await Run(
            """<task id="t"><extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></extensionElements></task>""",
            FormsProcess.AltinnNamespace
        );
        Assert.Empty(run.Findings);
        Assert.Empty(run.Step("app.process").ChangedFiles);
    }

    [Fact]
    public async Task AnUnreadableProcessBlocksTheMigration()
    {
        var run = await Run("<");
        Assert.Equal(StepStatus.Blocked, run.Step("app.process").Status);
    }
}
