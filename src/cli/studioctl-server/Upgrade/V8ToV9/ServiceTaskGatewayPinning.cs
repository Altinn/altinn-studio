using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Pins <c>connectedDataTypeId</c> on conditional exclusive gateways downstream of an inserted service task.
/// In v8 the model came from the preceding task on the path taken. A gateway binding applies to every path,
/// including those where the upgrade inserts no service task.
/// </summary>
internal static class ServiceTaskGatewayPinning
{
    public sealed record Outcome(
        string GatewayId,
        int Line,
        string? DataTypeId,
        ValueList<string> Sources,
        ValueList<string> Missing
    )
    {
        public Finding Warning(AppPath path, string topic)
        {
            var evidence = new Evidence(path, Line, GatewayId);
            if (DataTypeId is null)
                return Finding.Warning(
                    $"{topic}.unknownGatewayModel",
                    $"Gateway '{GatewayId}' has no clear UI model across the paths from [{string.Join(", ", Sources)}]. "
                        + "Without <altinn:connectedDataTypeId>, form reads that omit the data type can fail after an "
                        + "automatic PDF or eFormidling task or use a custom PDF folder's defaultDataType. "
                        + "Set one model if it works for every path. Otherwise name the data types in the conditions or split the gateway.",
                    [evidence]
                );

            var message =
                $"Gateway '{GatewayId}' now has <altinn:connectedDataTypeId>{DataTypeId}</altinn:connectedDataTypeId> "
                + "to preserve the UI model used by its conditions.";
            if (Missing.Count > 0)
                message +=
                    $" There was no UI model for [{string.Join(", ", Missing)}]. Check that '{DataTypeId}' also works on those paths.";
            return Finding.Warning($"{topic}.pinnedGatewayModel", message, [evidence]);
        }
    }

    public static Func<string, TaskUiModel> ReportUnreadableSettingsOnce(
        MigrationRun run,
        Func<string, TaskUiModel> lookup
    )
    {
        var reported = new HashSet<AppPath>();
        return taskId =>
        {
            var model = lookup(taskId);
            if (model.Problem is { } problem && reported.Add(problem.Path))
                run.Report(
                    Finding.Warning(
                        "process.unreadableModelSettings",
                        $"Could not determine the gateway model from {problem.Path}. Check {problem.Symbol}.",
                        [problem]
                    )
                );
            return model;
        };
    }

    /// <summary>Uses the process as it was at the start of this migration.</summary>
    public static ValueList<Outcome> PinDownstreamGateways(
        V9ProcessGraph graph,
        V9ProcessWriter writer,
        string startElementId,
        Func<string, TaskUiModel> modelForTask,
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

            var pin = ResolveModel(graph, gatewayId, gateway.Entry.Range.Start.Line, modelForTask);
            if (pin.DataTypeId is { } dataTypeId)
                writer.SetGatewayConnectedDataType(gateway.Entry, dataTypeId);
            outcomes.Add(pin);
        }

        return [.. outcomes];
    }

    private static Outcome ResolveModel(
        V9ProcessGraph graph,
        string gatewayId,
        int line,
        Func<string, TaskUiModel> modelForTask
    )
    {
        var sources = PrecedingSources(graph, gatewayId);
        var models = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();
        var unreadable = false;
        foreach (var source in sources)
        {
            if (graph.ElementsWithId(source) is not [{ LocalName: "task" or "serviceTask" }])
            {
                unreadable = true;
                continue;
            }

            var model = modelForTask(source);
            if (model.Problem is not null)
                unreadable = true;
            else if (model.DataTypeId is { } id)
                models.Add(id);
            else
                missing.Add(source);
        }

        // An inserted task without a UI folder loses the model even on paths that had one.
        var dataTypeId = !unreadable && models.Count == 1 ? models.Single() : null;
        return new Outcome(gatewayId, line, dataTypeId, sources, [.. missing]);
    }

    private static ValueList<string> PrecedingSources(V9ProcessGraph graph, string gatewayId)
    {
        var sources = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { gatewayId };
        var pending = new Stack<string>();
        pending.Push(gatewayId);
        while (pending.TryPop(out var current))
        {
            foreach (var flow in graph.IncomingFlows(current))
            {
                var source = flow.Value.Source;
                if (!visited.Add(source))
                    continue;

                if (graph.ElementsWithId(source) is [{ LocalName: "exclusiveGateway" }])
                    pending.Push(source);
                else
                    sources.Add(source);
            }
        }

        return [.. sources];
    }
}
