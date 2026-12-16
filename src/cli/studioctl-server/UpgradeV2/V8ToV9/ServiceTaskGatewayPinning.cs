using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Pins <c>connectedDataTypeId</c> on conditional exclusive gateways downstream of an inserted service task.
/// In v8 those gateways inferred their data model from the task preceding them; inserting a service task in
/// front of them changes which task precedes them, so v9 needs the data model pinned explicitly.
/// </summary>
internal static class ServiceTaskGatewayPinning
{
    public readonly record struct Outcome(string GatewayId, int Line, bool Pinned);

    public static ValueList<Outcome> PinDownstreamGateways(
        V9ProcessGraph graph,
        V9ProcessWriter writer,
        string startElementId,
        string? dataTypeId,
        HashSet<string>? handledGateways = null
    )
    {
        var outcomes = new List<Outcome>();
        foreach (var gateway in graph.ReachableExclusiveGateways(startElementId))
        {
            var gatewayId = gateway.Value.Id;
            if (gateway.Value.ConnectedDataTypeId is not null)
                continue;

            var hasConditions = graph.OutgoingFlows(gatewayId).Any(flow => flow.Value.ConditionExpression is not null);
            if (!hasConditions)
                continue;

            if (handledGateways is not null && !handledGateways.Add(gatewayId))
                continue;

            if (dataTypeId is not null)
            {
                writer.SetGatewayConnectedDataType(gateway.Entry, dataTypeId);
                outcomes.Add(new Outcome(gatewayId, gateway.Entry.Range.Start.Line, Pinned: true));
            }
            else
            {
                outcomes.Add(new Outcome(gatewayId, gateway.Entry.Range.Start.Line, Pinned: false));
            }
        }

        return [.. outcomes];
    }
}
