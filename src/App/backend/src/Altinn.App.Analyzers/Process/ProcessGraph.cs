using System.Xml.Linq;

namespace Altinn.App.Analyzers.Process;

/// <summary>
/// The process as the runtime moves an instance through it (<c>ProcessReader</c> and <c>ProcessNavigator</c> in
/// Altinn.App.Core): the nodes it loads from the process's direct children, which are the start events, tasks,
/// service tasks, exclusive gateways and end events, and the sequence flows between them. See
/// <see cref="ProcessFlowUtils"/> for how the runtime follows a flow.
/// </summary>
internal sealed class ProcessGraph
{
    /// <param name="process">The process the runtime binds.</param>
    internal ProcessGraph(XElement process)
    {
        foreach (var element in process.Elements())
        {
            if (element.Name == ProcessFile.SequenceFlow)
            {
                Flows.Add(element);
                if (element.Attribute("sourceRef")?.Value is { } sourceRef)
                {
                    AddTo(FlowsBySource, sourceRef, element);
                }
            }
            else if (IsNode(element.Name))
            {
                Nodes.Add(element);
                if (Id(element) is { } id)
                {
                    AddTo(NodesById, id, element);
                }
            }
        }
    }

    /// <summary>The nodes, in document order.</summary>
    internal List<XElement> Nodes { get; } = [];

    /// <summary>The sequence flows, in document order.</summary>
    internal List<XElement> Flows { get; } = [];

    /// <summary>Every node with the id, as <c>GetNextElements</c> finds them all.</summary>
    internal Dictionary<string, List<XElement>> NodesById { get; } = new(StringComparer.Ordinal);

    /// <summary>The sequence flows by their <c>sourceRef</c>.</summary>
    internal Dictionary<string, List<XElement>> FlowsBySource { get; } = new(StringComparer.Ordinal);

    /// <summary>The ids of the start events and of every node an instance can move on to from them.</summary>
    internal HashSet<string> ReachableIds()
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        foreach (var node in Nodes)
        {
            if (node.Name == ProcessFile.StartEvent && Id(node) is { } id && reached.Add(id))
            {
                pending.Push(id);
            }
        }

        Follow(reached, pending);
        return reached;
    }

    /// <summary>The ids of every node an instance can move on to from the node, whichever way it leaves it.</summary>
    internal HashSet<string> ReachableFrom(string nodeId)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(nodeId);
        Follow(reached, pending);
        return reached;
    }

    /// <summary>
    /// The ids of every node an instance can move on to once it has left the task in any way but by the action, which
    /// is every flow out of the task but one that a gateway right after it takes for that action alone. Coming back
    /// to the task leads nowhere new: the instance again leaves it by the action or not.
    /// </summary>
    internal HashSet<string> ReachableWithout(string taskId, string action)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        var gateways = new HashSet<XElement>();
        var leaving = new Stack<XElement>(FlowsBySource.TryGetValue(taskId, out var flows) ? flows : []);
        while (leaving.Count > 0)
        {
            if (
                leaving.Pop().Attribute("targetRef")?.Value is not { } targetRef
                || !NodesById.TryGetValue(targetRef, out var targets)
            )
            {
                continue;
            }

            foreach (var target in targets)
            {
                if (target.Name != ProcessFile.ExclusiveGateway)
                {
                    if (reached.Add(targetRef))
                    {
                        pending.Push(targetRef);
                    }
                }
                else if (gateways.Add(target))
                {
                    // The gateway does not evaluate its default, so the default's condition rules nothing out. It
                    // takes the default only when no other flow holds (ProcessNavigator).
                    var defaultId = target.Attribute("default")?.Value;
                    var listed = ListedFlows(target);
                    var others = listed.Where(flow => defaultId is not { Length: > 0 } || Id(flow) != defaultId);
                    var takesDefaultForActionOnly = others.Any(flow =>
                        flow.Element(ProcessFile.ConditionExpression) is { } condition
                        && ProcessFlowUtils.HoldsForEveryActionBut(condition.Value, action)
                    );
                    foreach (var flow in listed)
                    {
                        var isDefault = defaultId is { Length: > 0 } && Id(flow) == defaultId;
                        if (
                            isDefault
                                ? !takesDefaultForActionOnly
                                : flow.Element(ProcessFile.ConditionExpression) is not { } condition
                                    || !ProcessFlowUtils.HoldsOnlyForAction(condition.Value, action)
                        )
                        {
                            leaving.Push(flow);
                        }
                    }
                }
            }
        }

        Follow(reached, pending, notThrough: taskId);
        return reached;
    }

    private void Follow(HashSet<string> reached, Stack<string> pending, string? notThrough = null)
    {
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            if (id == notThrough || !NodesById.TryGetValue(id, out var nodes))
            {
                continue;
            }

            foreach (var node in nodes)
            {
                foreach (var flow in FollowedFlows(node, id))
                {
                    if (
                        flow.Attribute("targetRef")?.Value is { } targetRef
                        && NodesById.ContainsKey(targetRef)
                        && reached.Add(targetRef)
                    )
                    {
                        pending.Push(targetRef);
                    }
                }
            }
        }
    }

    /// <summary>The flows the runtime takes out of the gateway (<c>GetOutgoingSequenceFlows</c>), in document order.</summary>
    internal List<XElement> ListedFlows(XElement gateway)
    {
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var outgoing in gateway.Elements(ProcessFile.Outgoing))
        {
            listed.Add(outgoing.Value);
        }

        return Flows.Where(f => Id(f) is { } id && listed.Contains(id)).ToList();
    }

    internal bool LeadsToNode(XElement flow) =>
        flow.Attribute("targetRef")?.Value is { } targetRef && NodesById.ContainsKey(targetRef);

    /// <summary>The elements the runtime moves an instance between (see <c>Process.cs</c> in Altinn.App.Core).</summary>
    internal static bool IsNode(XName name) =>
        name == ProcessFile.StartEvent
        || name == ProcessFile.Task
        || name == ProcessFile.ServiceTask
        || name == ProcessFile.ExclusiveGateway
        || name == ProcessFile.EndEvent;

    internal static string? Id(XElement element) => element.Attribute("id")?.Value is { Length: > 0 } id ? id : null;

    // The flows the runtime follows out of the node.
    private List<XElement> FollowedFlows(XElement node, string nodeId)
    {
        if (node.Name == ProcessFile.EndEvent)
        {
            return [];
        }

        if (node.Name == ProcessFile.ExclusiveGateway)
        {
            return ListedFlows(node);
        }

        return FlowsBySource.TryGetValue(nodeId, out var leaving) ? leaving : [];
    }

    private static void AddTo(Dictionary<string, List<XElement>> map, string key, XElement element)
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = [];
        }

        list.Add(element);
    }
}
