using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class ServiceTaskGatewayPinningTests
{
    private const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\"";

    private static FormsProcessDocument Process(params string[] elements)
    {
        var xml =
            $"<bpmn:definitions {Namespaces}>\n  <bpmn:process id=\"p\">\n"
            + string.Concat(elements.Select(e => "    " + e + "\n"))
            + "  </bpmn:process>\n</bpmn:definitions>\n";
        Assert.True(FormsProcessDocument.TryParse(TextContent.From(xml).Encode(), out var doc, out _));
        return doc;
    }

    private static string Flow(string id, string source, string target, string? condition = null) =>
        condition is null
            ? $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\" />"
            : $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\"><bpmn:conditionExpression>{condition}</bpmn:conditionExpression></bpmn:sequenceFlow>";

    [Fact]
    public void PinsUnpinnedConditionalGatewaysDownstreamAndSkipsAlreadyPinnedOrUnconditional()
    {
        var doc = Process(
            "<bpmn:exclusiveGateway id=\"Gw_Pass\" />",
            "<bpmn:exclusiveGateway id=\"Gw_Already\"><bpmn:extensionElements><altinn:gatewayExtension><altinn:connectedDataTypeId>kept</altinn:connectedDataTypeId></altinn:gatewayExtension></bpmn:extensionElements></bpmn:exclusiveGateway>",
            "<bpmn:exclusiveGateway id=\"Gw_Target\" />",
            "<bpmn:endEvent id=\"End_1\" />",
            """<bpmn:task id="A" />""",
            Flow("F0", "A", "Gw_Pass"),
            Flow("F1", "Gw_Pass", "Gw_Already"),
            Flow("F2", "Gw_Already", "Gw_Target", "[\"equals\", [\"dataModel\", \"a\"], true]"),
            Flow("F3", "Gw_Target", "End_1", "[\"equals\", [\"dataModel\", \"b\"], true]"),
            Flow("F4", "Gw_Target", "Gw_Pass")
        );
        var graph = new V9ProcessGraph(doc);
        var edit = doc.Edit();
        var writer = new V9ProcessWriter(edit);

        var outcomes = ServiceTaskGatewayPinning.PinDownstreamGateways(
            graph,
            writer,
            "Gw_Pass",
            id => id == "A" ? new TaskUiModel("model") : default
        );

        var outcome = Assert.Single(outcomes);
        Assert.Equal(("Gw_Target", 5, "model"), (outcome.GatewayId, outcome.Line, outcome.DataTypeId));
        var updated = edit.ToContent().Value;
        Assert.Contains("<altinn:connectedDataTypeId>kept</altinn:connectedDataTypeId>", updated);
        Assert.Contains("<altinn:connectedDataTypeId>model</altinn:connectedDataTypeId>", updated);
    }

    [Fact]
    public void APathFromTheStartEventPreventsBindingTheOtherTasksModel()
    {
        var doc = Process(
            """<bpmn:startEvent id="Start" />""",
            """<bpmn:task id="A" />""",
            """<bpmn:exclusiveGateway id="Shared" />""",
            """<bpmn:endEvent id="End" />""",
            Flow("F1", "Start", "Shared"),
            Flow("F2", "A", "Shared"),
            Flow("F3", "Shared", "End", """["dataModel","a"]""")
        );

        var outcomes = ServiceTaskGatewayPinning.PinDownstreamGateways(
            new V9ProcessGraph(doc),
            new V9ProcessWriter(doc.Edit()),
            "Shared",
            id => id == "A" ? new TaskUiModel("model") : default
        );

        Assert.Null(Assert.Single(outcomes).DataTypeId);
    }

    [Fact]
    public void ASecondSourceThroughAnotherGatewayOnlyAffectsTheSharedPartOfTheChain()
    {
        var doc = Process(
            """<bpmn:task id="A" />""",
            """<bpmn:task id="B" />""",
            """<bpmn:exclusiveGateway id="First" />""",
            """<bpmn:exclusiveGateway id="Pass" />""",
            """<bpmn:exclusiveGateway id="Shared" />""",
            """<bpmn:endEvent id="End" />""",
            Flow("F1", "A", "First"),
            Flow("F2", "First", "Shared", """["dataModel","a"]"""),
            Flow("F3", "B", "Pass"),
            Flow("F4", "Pass", "Shared"),
            Flow("F5", "Shared", "End", """["dataModel","b"]""")
        );
        var graph = new V9ProcessGraph(doc);
        var writer = new V9ProcessWriter(doc.Edit());

        var outcomes = ServiceTaskGatewayPinning.PinDownstreamGateways(
            graph,
            writer,
            "First",
            id => new TaskUiModel(id)
        );

        Assert.Collection(
            outcomes,
            first => Assert.Equal(("First", "A"), (first.GatewayId, first.DataTypeId)),
            shared =>
            {
                Assert.Equal("Shared", shared.GatewayId);
                Assert.Null(shared.DataTypeId);
                Assert.Equal(["A", "B"], shared.Sources.Order(StringComparer.Ordinal));
            }
        );
    }
}
