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
            Flow("F1", "Gw_Pass", "Gw_Already"),
            Flow("F2", "Gw_Already", "Gw_Target", "[\"equals\", [\"dataModel\", \"a\"], true]"),
            Flow("F3", "Gw_Target", "End_1", "[\"equals\", [\"dataModel\", \"b\"], true]"),
            Flow("F4", "Gw_Target", "Gw_Pass")
        );
        var graph = new V9ProcessGraph(doc);
        var edit = doc.Edit();
        var writer = new V9ProcessWriter(edit);

        var outcomes = ServiceTaskGatewayPinning.PinDownstreamGateways(graph, writer, "Gw_Pass", "model");

        var outcome = Assert.Single(outcomes);
        Assert.Equal(("Gw_Target", 5, true), (outcome.GatewayId, outcome.Line, outcome.Pinned));
        var updated = edit.ToContent().Value;
        Assert.Contains("<altinn:connectedDataTypeId>kept</altinn:connectedDataTypeId>", updated);
        Assert.Contains("<altinn:connectedDataTypeId>model</altinn:connectedDataTypeId>", updated);
    }

    [Fact]
    public void ReportsUnpinnedOutcomeWhenDataTypeIsNullAndDeduplicatesAcrossHandledGateways()
    {
        var doc = Process(
            "<bpmn:exclusiveGateway id=\"Gw_Shared\" />",
            "<bpmn:endEvent id=\"End_1\" />",
            Flow("F1", "Gw_Shared", "End_1", "[\"equals\", [\"dataModel\", \"a\"], true]")
        );
        var graph = new V9ProcessGraph(doc);
        var edit = doc.Edit();
        var writer = new V9ProcessWriter(edit);
        var handled = new HashSet<string>(StringComparer.Ordinal);

        var first = ServiceTaskGatewayPinning.PinDownstreamGateways(
            graph,
            writer,
            "Gw_Shared",
            dataTypeId: null,
            handled
        );
        var second = ServiceTaskGatewayPinning.PinDownstreamGateways(
            graph,
            writer,
            "Gw_Shared",
            dataTypeId: "model",
            handled
        );

        var outcome = Assert.Single(first);
        Assert.Equal(("Gw_Shared", 3, false), (outcome.GatewayId, outcome.Line, outcome.Pinned));
        Assert.Empty(second);
        Assert.DoesNotContain("connectedDataTypeId", edit.ToContent().Value, StringComparison.Ordinal);
    }
}
