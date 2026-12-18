using System.Linq;
using Altinn.Studio.Common.Domain.App;
using Xunit;
using static Altinn.Studio.Common.Tests.Domain.App.ProcessFixture;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class V9ProcessGraphTests
{
    private static string Flow(string id, string source, string target, string? condition = null) =>
        condition is null
            ? $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\" />"
            : $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\"><bpmn:conditionExpression>{condition}</bpmn:conditionExpression></bpmn:sequenceFlow>";

    [Fact]
    public void IndexesElementsTasksGatewaysAndFlowsInDocumentOrder()
    {
        var doc = Process(
            "<bpmn:startEvent id=\"Start_1\" />",
            Typed("Task_1", "data"),
            "<bpmn:exclusiveGateway id=\"Gw_1\" />",
            Typed("PdfTask_Task_1", "pdf", "serviceTask"),
            "<bpmn:endEvent id=\"End_1\" />",
            Flow("F1", "Start_1", "Task_1"),
            Flow("F2", "Task_1", "Gw_1"),
            Flow("F3", "Gw_1", "PdfTask_Task_1", "[\"equals\", [\"gatewayAction\"], \"sign\"]"),
            Flow("F4", "Gw_1", "End_1"),
            Flow("F5", "PdfTask_Task_1", "End_1")
        );

        var graph = new V9ProcessGraph(doc);

        Assert.True(graph.ContainsElementId("Task_1"));
        Assert.False(graph.ContainsElementId("Missing"));
        Assert.Single(graph.ElementsWithId("Task_1"));
        Assert.Empty(graph.ElementsWithId("Missing"));

        Assert.Equal(["Task_1", "PdfTask_Task_1"], graph.Tasks.Select(t => t.Value.Id));
        Assert.True(graph.TryGetTask("Task_1", out var task));
        Assert.Equal("data", task.Value.TaskType);
        Assert.False(graph.TryGetTask("Missing", out _));

        var gw = Assert.Single(graph.ReachableExclusiveGateways("Gw_1"));
        Assert.Equal("Gw_1", gw.Value.Id);
        Assert.Empty(graph.ReachableExclusiveGateways("Task_1"));
        Assert.True(graph.TryGetExclusiveGateway("Gw_1", out var found));
        Assert.Same(gw, found);
        Assert.False(graph.TryGetExclusiveGateway("Task_1", out _));

        Assert.Equal(["F3", "F4"], graph.OutgoingFlows("Gw_1").Select(f => f.Value.Id));
        Assert.Equal(["F2"], graph.IncomingFlows("Gw_1").Select(f => f.Value.Id));
        Assert.Equal(["F4", "F5"], graph.IncomingFlows("End_1").Select(f => f.Value.Id));
        Assert.Empty(graph.OutgoingFlows("End_1"));
    }

    [Fact]
    public void SkipsUnparseablePartsAndKeepsFirstParsedTaskOrGatewayPerId()
    {
        var doc = Process(
            "<bpmn:task id=\"Broken\" />",
            Typed("Dup", "data"),
            Typed("Dup", "signing"),
            "<bpmn:exclusiveGateway />",
            "<bpmn:exclusiveGateway id=\"Gw\" default=\"F1\" />",
            "<bpmn:exclusiveGateway id=\"Gw\" default=\"F2\" />",
            "<bpmn:sequenceFlow id=\"NoTarget\" sourceRef=\"Dup\" />",
            Flow("Valid", "Dup", "Gw")
        );

        var graph = new V9ProcessGraph(doc);

        Assert.Equal(2, graph.ElementsWithId("Dup").Count);
        Assert.Equal(["Dup", "Dup"], graph.Tasks.Select(t => t.Value.Id));
        Assert.True(graph.TryGetTask("Dup", out var task));
        Assert.Equal("data", task.Value.TaskType);
        Assert.False(graph.TryGetTask("Broken", out _));

        var gw = Assert.Single(graph.ReachableExclusiveGateways("Gw"));
        Assert.Equal("F1", gw.Value.DefaultFlowId);

        var flow = Assert.Single(graph.OutgoingFlows("Dup"));
        Assert.Equal("Valid", flow.Value.Id);
    }

    [Fact]
    public void ReachableExclusiveGatewaysWalksDepthFirstStopsAtNonGatewaysAndHandlesCycles()
    {
        var doc = Process(
            Typed("Task_1", "data"),
            Typed("Task_2", "data"),
            "<bpmn:exclusiveGateway id=\"Gw_1\" />",
            "<bpmn:exclusiveGateway id=\"Gw_2\" />",
            "<bpmn:exclusiveGateway id=\"Gw_3\" />",
            "<bpmn:exclusiveGateway id=\"Gw_4\" />",
            "<bpmn:exclusiveGateway id=\"Gw_AfterTask\" />",
            Flow("F1", "Task_1", "Gw_1"),
            Flow("F2", "Gw_1", "Gw_2"),
            Flow("F3", "Gw_1", "Gw_3"),
            Flow("F4", "Gw_2", "Gw_4"),
            Flow("F5", "Gw_3", "Gw_4"),
            Flow("F6", "Gw_4", "Gw_1"),
            Flow("F7", "Gw_4", "Task_2"),
            Flow("F8", "Task_2", "Gw_AfterTask")
        );

        var graph = new V9ProcessGraph(doc);

        Assert.Empty(graph.ReachableExclusiveGateways("Task_1"));
        Assert.Empty(graph.ReachableExclusiveGateways("Missing"));
        Assert.Equal(
            ["Gw_1", "Gw_2", "Gw_4", "Gw_3"],
            graph.ReachableExclusiveGateways("Gw_1").Select(g => g.Value.Id)
        );
        Assert.Equal(["Gw_AfterTask"], graph.ReachableExclusiveGateways("Gw_AfterTask").Select(g => g.Value.Id));
    }

    private static string Gateway(string id, params string[] outgoing) =>
        $"<bpmn:exclusiveGateway id=\"{id}\">"
        + string.Concat(outgoing.Select(flow => $"<bpmn:outgoing>{flow}</bpmn:outgoing>"))
        + "</bpmn:exclusiveGateway>";

    [Fact]
    public void AnElementLeadsToAnotherByTheFlowsTheAppFollows()
    {
        // The gateway lists F3 only, so F4 is not followed, and nothing is followed from the end event.
        var graph = new V9ProcessGraph(
            Process(
                "<bpmn:startEvent id=\"Start\" />",
                Typed("Task_1", "data"),
                Gateway("Gw", "F3"),
                Typed("Task_2", "data"),
                Typed("Task_3", "data"),
                Typed("Unreached", "data"),
                "<bpmn:endEvent id=\"End\" />",
                Flow("F1", "Start", "Task_1"),
                Flow("F2", "Task_1", "Gw"),
                Flow("F3", "Gw", "Task_2"),
                Flow("F4", "Gw", "Task_3"),
                Flow("F5", "Task_2", "End"),
                Flow("F6", "End", "Task_3"),
                Flow("F7", "Unreached", "Task_2")
            )
        );

        Assert.True(graph.LeadsTo("Task_1", "Task_2"));
        Assert.True(graph.LeadsTo("Task_1", "End"));
        Assert.False(graph.LeadsTo("Task_1", "Task_3"));
        Assert.False(graph.LeadsTo("Task_2", "Task_1"));
        Assert.False(graph.LeadsTo("Task_1", "Task_1"));

        // An instance never comes to a task that nothing leads to from a start event.
        Assert.False(graph.LeadsTo("Unreached", "Task_2"));
        Assert.False(graph.LeadsToUnlessRejected("Unreached", "Task_2"));
    }

    [Theory]
    [InlineData("[\"equals\", [\"gatewayAction\"], \"reject\"]", null, false)]
    [InlineData("[\"equals\", \"reject\", [\"gatewayAction\"]]", null, false)]
    [InlineData("[\"equals\", [\"gatewayAction\"], \"sign\"]", null, true)]
    [InlineData("[\"notEquals\", [\"gatewayAction\"], \"reject\"]", null, true)]
    [InlineData("not an expression", null, true)]
    // A gateway takes its default flow without evaluating the condition of it.
    [InlineData("[\"equals\", [\"gatewayAction\"], \"reject\"]", "F3", true)]
    public void AFlowThatAGatewayRightAfterATaskTakesForRejectAloneDoesNotLeadOnFromTheTask(
        string condition,
        string? defaultFlow,
        bool leadsOn
    )
    {
        string gateway = Gateway("Gw", "F3", "F4");
        if (defaultFlow is not null)
        {
            gateway = gateway.Replace("id=\"Gw\"", $"id=\"Gw\" default=\"{defaultFlow}\"");
        }

        var graph = new V9ProcessGraph(
            Process(
                "<bpmn:startEvent id=\"Start\" />",
                Typed("Task_1", "signing"),
                gateway,
                Typed("Task_2", "signing"),
                "<bpmn:endEvent id=\"End\" />",
                Flow("F1", "Start", "Task_1"),
                Flow("F2", "Task_1", "Gw"),
                Flow("F3", "Gw", "Task_2", condition),
                Flow("F4", "Gw", "End"),
                Flow("F5", "Task_2", "Task_1")
            )
        );

        Assert.True(graph.LeadsTo("Task_1", "Task_2"));
        Assert.Equal(leadsOn, graph.LeadsToUnlessRejected("Task_1", "Task_2"));
        Assert.True(graph.LeadsToUnlessRejected("Task_2", "Task_1"));
    }

    [Fact]
    public void AFlowForRejectFurtherOnStillLeadsOn()
    {
        // Only the gateway right after the task decides how the instance left the task.
        var graph = new V9ProcessGraph(
            Process(
                "<bpmn:startEvent id=\"Start\" />",
                Typed("Task_1", "signing"),
                Typed("Task_2", "data"),
                Gateway("Gw", "F3"),
                Typed("Task_3", "signing"),
                Flow("F1", "Start", "Task_1"),
                Flow("F2", "Task_1", "Task_2"),
                Flow("F2b", "Task_2", "Gw"),
                Flow("F3", "Gw", "Task_3", "[\"equals\", [\"gatewayAction\"], \"reject\"]")
            )
        );

        Assert.True(graph.LeadsToUnlessRejected("Task_1", "Task_3"));
        Assert.False(graph.LeadsToUnlessRejected("Task_2", "Task_3"));
    }
}
