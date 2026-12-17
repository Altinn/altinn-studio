using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Takes elements out of a process and leads the flows to them on to what came after. The process it answers about is
/// the one with the elements already out, and <see cref="Write"/> changes the file.
/// </summary>
internal sealed class ProcessRewiring(FormsProcessDocument document)
{
    private readonly V9ProcessGraph _graph = new(document);
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);

    // The flows that lead somewhere else now, by id, each with the flows it goes past to get there.
    private readonly Dictionary<string, (V9ProcessGraph.Flow Flow, List<V9ProcessGraph.Flow> Past)> _led = new(
        StringComparer.Ordinal
    );

    public IEnumerable<V9ProcessGraph.Task> Tasks => _graph.Tasks.Where(task => !_removed.Contains(task.Value.Id));

    public string Target(V9ProcessGraph.Flow flow) =>
        flow.Value.Id is { } id && _led.TryGetValue(id, out var led) ? led.Past[^1].Value.Target : flow.Value.Target;

    public List<V9ProcessGraph.Flow> Outgoing(string id) => [.. _graph.OutgoingFlows(id).Where(IsLeft)];

    public List<V9ProcessGraph.Flow> Incoming(string id) =>
        [
            .. _graph
                .IncomingFlows(id)
                .Concat(_led.Values.Select(led => led.Flow).Where(flow => flow.Value.Target != id))
                .Where(flow => IsLeft(flow) && Target(flow) == id),
        ];

    public V9ProcessGraph.Task? Task(string id) =>
        !_removed.Contains(id) && _graph.TryGetTask(id, out var task) ? task : null;

    public V9ProcessGraph.Gateway? ExclusiveGateway(string id) =>
        !_removed.Contains(id) && _graph.TryGetExclusiveGateway(id, out var gateway) ? gateway : null;

    public bool IsGateway(string id) =>
        _graph
            .ElementsWithId(id)
            .Any(element => element.LocalName.EndsWith("Gateway", StringComparison.OrdinalIgnoreCase));

    public bool Exists(string id) => !_removed.Contains(id) && _graph.ContainsElementId(id);

    /// <summary>
    /// Leads a flow to where <paramref name="continuation"/> leads, and takes out the elements, which
    /// <paramref name="continuation"/> is one of. Does nothing and returns <c>false</c> when something else in the
    /// process names one of them, or when the ids do not tell the elements apart.
    /// </summary>
    public bool TryTakeOut(V9ProcessGraph.Flow flow, V9ProcessGraph.Flow continuation, params string?[] elements)
    {
        var ids = elements.OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (
            flow.Value.Id is not { } flowId
            || ids.Count != elements.Length
            || ids.Append(flowId).Any(id => _graph.ElementsWithId(id).Count != 1)
            || !Exists(Target(continuation))
            || ids.Contains(Target(continuation))
            || document.NamesBesideFlows(ids)
        )
            return false;

        if (!_led.TryGetValue(flowId, out var led))
            led = (flow, []);
        led.Past.Add(continuation);
        if (continuation.Value.Id is { } id && _led.Remove(id, out var further))
            led.Past.AddRange(further.Past);
        _led[flowId] = led;
        _removed.UnionWith(ids);
        return true;
    }

    public void Write(V9ProcessWriter writer)
    {
        foreach (var (flow, past) in _led.Values.Where(led => IsLeft(led.Flow)))
            writer.LeadPast(flow.Entry, [.. past.Select(passed => passed.Entry)]);
        writer.Remove([.. document.Elements.Where(element => element.Id is { } id && _removed.Contains(id))]);
    }

    private bool IsLeft(V9ProcessGraph.Flow flow) => flow.Value.Id is not { } id || !_removed.Contains(id);
}
