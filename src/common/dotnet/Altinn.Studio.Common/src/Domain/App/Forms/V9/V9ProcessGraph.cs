using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A graph view of a <see cref="FormsProcessDocument"/> parsed as v9 of the app library reads it: elements by id,
/// parsed tasks and exclusive gateways, outgoing and incoming sequence flows, and gateway reachability. Parts that do
/// not parse as v9 are skipped.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9ProcessGraph
{
    private readonly Dictionary<string, ValueList<ProcessElementEntry>> _elementsById;
    private readonly Dictionary<string, Task> _tasksById;
    private readonly Dictionary<string, Gateway> _gatewaysById;
    private readonly Dictionary<string, ValueList<Flow>> _outgoingBySource;
    private readonly Dictionary<string, ValueList<Flow>> _incomingByTarget;
    private readonly List<XmlSourceElement> _allFlows = [];
    private readonly Dictionary<string, List<XmlSourceElement>> _nodesById = new(StringComparer.Ordinal);
    private readonly HashSet<string> _fromStart = new(StringComparer.Ordinal);

    /// <summary>Builds the graph of a process document using <see cref="V9ProcessParser"/>.</summary>
    public V9ProcessGraph(FormsProcessDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        var parser = new V9ProcessParser(document);

        var elements = new Dictionary<string, List<ProcessElementEntry>>(StringComparer.Ordinal);
        foreach (ProcessElementEntry element in document.Elements)
        {
            if (element.Id is null)
            {
                continue;
            }

            if (!elements.TryGetValue(element.Id, out List<ProcessElementEntry>? list))
            {
                list = [];
                elements.Add(element.Id, list);
            }

            list.Add(element);
        }

        _elementsById = Freeze(elements);

        var tasks = new List<Task>();
        _tasksById = new Dictionary<string, Task>(StringComparer.Ordinal);
        foreach (ProcessTaskEntry entry in document.Tasks)
        {
            if (!parser.TryParse(entry, out V9ProcessTask? parsed, out _))
            {
                continue;
            }

            var node = new Task(entry, parsed);
            tasks.Add(node);
            AddFirst(_tasksById, parsed.Id, node);
        }

        Tasks = [.. tasks];

        _gatewaysById = new Dictionary<string, Gateway>(StringComparer.Ordinal);
        foreach (ExclusiveGatewayEntry entry in document.ExclusiveGateways)
        {
            if (parser.TryParse(entry, out V9ExclusiveGateway? parsed, out _))
            {
                AddFirst(_gatewaysById, parsed.Id, new Gateway(entry, parsed));
            }
        }

        var outgoing = new Dictionary<string, List<Flow>>(StringComparer.Ordinal);
        var incoming = new Dictionary<string, List<Flow>>(StringComparer.Ordinal);
        foreach (SequenceFlowEntry entry in document.SequenceFlows)
        {
            if (!parser.TryParse(entry, out V9SequenceFlow? parsed, out _))
            {
                continue;
            }

            var flow = new Flow(entry, parsed);
            Add(outgoing, parsed.Source, flow);
            Add(incoming, parsed.Target, flow);
        }

        _outgoingBySource = Freeze(outgoing);
        _incomingByTarget = Freeze(incoming);

        var starts = new Stack<string>();
        foreach (ProcessElementEntry element in document.Elements)
        {
            XmlSourceElement node = element.Node;
            if (node.Is(FormsProcess.BpmnNamespace, SequenceFlowEntry.Element))
            {
                _allFlows.Add(node);
            }
            else if (
                node.NamespaceUri == FormsProcess.BpmnNamespace
                && node.LocalName is StartEvent or "task" or "serviceTask" or ExclusiveGatewayEntry.Element or EndEvent
                && element.Id is { Length: > 0 } id
            )
            {
                if (!_nodesById.TryGetValue(id, out List<XmlSourceElement>? nodes))
                {
                    nodes = [];
                    _nodesById.Add(id, nodes);
                }

                nodes.Add(node);
                if (node.LocalName == StartEvent && _fromStart.Add(id))
                {
                    starts.Push(id);
                }
            }
        }

        Follow(_fromStart, starts, notThrough: null);
    }

    private const string StartEvent = "startEvent";
    private const string EndEvent = "endEvent";

    /// <summary>
    /// Whether an instance can come to the element with <paramref name="fromId"/>, and can come from it to the one
    /// with <paramref name="toId"/>, as the app moves an instance: from a gateway by the sequence flows the gateway
    /// lists as outgoing, from an end event by none, and from any other element by the flows that leave it.
    /// </summary>
    public bool LeadsTo(string fromId, string toId)
    {
        SerializationCompat.ThrowIfNull(fromId, nameof(fromId));
        SerializationCompat.ThrowIfNull(toId, nameof(toId));
        if (fromId == toId || !_fromStart.Contains(fromId))
        {
            return false;
        }

        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(fromId);
        Follow(reached, pending, notThrough: null);
        return reached.Contains(toId);
    }

    /// <summary>
    /// Whether an instance can come to the task with <paramref name="taskId"/>, and can come from it to the element
    /// with <paramref name="toId"/> once it has left the task in any way but by rejecting it: by every flow out of
    /// the task but one that a gateway right after it takes for the <c>reject</c> action alone.
    /// </summary>
    public bool LeadsToUnlessRejected(string taskId, string toId)
    {
        SerializationCompat.ThrowIfNull(taskId, nameof(taskId));
        SerializationCompat.ThrowIfNull(toId, nameof(toId));
        if (taskId == toId || !_fromStart.Contains(taskId))
        {
            return false;
        }

        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        var gateways = new HashSet<XmlSourceElement>();
        var leaving = new Stack<XmlSourceElement>(FlowsFrom(taskId));
        while (leaving.Count > 0)
        {
            XmlSourceElement flow = leaving.Pop();
            if (
                flow.Attribute(string.Empty, "targetRef")?.Value is not { } target
                || !_nodesById.TryGetValue(target, out List<XmlSourceElement>? targets)
            )
            {
                continue;
            }

            foreach (XmlSourceElement node in targets)
            {
                if (node.LocalName != ExclusiveGatewayEntry.Element)
                {
                    if (reached.Add(target))
                    {
                        pending.Push(target);
                    }
                }
                else if (gateways.Add(node))
                {
                    // A gateway does not evaluate its default flow, so the condition of that one rules nothing out.
                    string? defaultId = node.Attribute(string.Empty, "default")?.Value;
                    foreach (XmlSourceElement listed in ListedFlows(node))
                    {
                        if (
                            (defaultId is { Length: > 0 } && listed.Attribute(string.Empty, "id")?.Value == defaultId)
                            || listed.Child(FormsProcess.BpmnNamespace, "conditionExpression") is not { } condition
                            || !HoldsOnlyForReject(condition.Text)
                        )
                        {
                            leaving.Push(listed);
                        }
                    }
                }
            }
        }

        Follow(reached, pending, notThrough: taskId);
        return reached.Contains(toId);
    }

    private void Follow(HashSet<string> reached, Stack<string> pending, string? notThrough)
    {
        while (pending.Count > 0)
        {
            string id = pending.Pop();
            if (id == notThrough || !_nodesById.TryGetValue(id, out List<XmlSourceElement>? nodes))
            {
                continue;
            }

            foreach (XmlSourceElement node in nodes)
            {
                IEnumerable<XmlSourceElement> followed = node.LocalName switch
                {
                    EndEvent => [],
                    ExclusiveGatewayEntry.Element => ListedFlows(node),
                    _ => FlowsFrom(id),
                };
                foreach (XmlSourceElement flow in followed)
                {
                    if (
                        flow.Attribute(string.Empty, "targetRef")?.Value is { } target
                        && _nodesById.ContainsKey(target)
                        && reached.Add(target)
                    )
                    {
                        pending.Push(target);
                    }
                }
            }
        }
    }

    private List<XmlSourceElement> FlowsFrom(string id)
    {
        var flows = new List<XmlSourceElement>();
        foreach (XmlSourceElement flow in _allFlows)
        {
            if (flow.Attribute(string.Empty, "sourceRef")?.Value == id)
            {
                flows.Add(flow);
            }
        }

        return flows;
    }

    private List<XmlSourceElement> ListedFlows(XmlSourceElement gateway)
    {
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (XmlSourceElement child in gateway.Children)
        {
            if (child.Is(FormsProcess.BpmnNamespace, "outgoing"))
            {
                listed.Add(child.Text);
            }
        }

        var flows = new List<XmlSourceElement>();
        foreach (XmlSourceElement flow in _allFlows)
        {
            if (flow.Attribute(string.Empty, "id")?.Value is { Length: > 0 } id && listed.Contains(id))
            {
                flows.Add(flow);
            }
        }

        return flows;
    }

    // Whether a condition is ["equals", ["gatewayAction"], "reject"], with the two in either order.
    private static bool HoldsOnlyForReject(string condition) =>
        FormsExpression.TryParse(condition, out FormsExpression? expression)
        && expression is FormsExpression.FunctionCall { Function: "equals", Arguments: { Count: 2 } arguments }
        && (
            (IsGatewayAction(arguments[0]) && IsReject(arguments[1]))
            || (IsGatewayAction(arguments[1]) && IsReject(arguments[0]))
        );

    private static bool IsGatewayAction(FormsExpression expression) =>
        expression is FormsExpression.FunctionCall { Function: "gatewayAction", Arguments.Count: 0 };

    private static bool IsReject(FormsExpression expression) => expression is FormsExpression.Text { Value: "reject" };

    /// <summary>Every task of the process that parses as v9, in document order.</summary>
    public ValueList<Task> Tasks { get; }

    /// <summary>Direct child elements of the process with <paramref name="id"/>, in document order.</summary>
    public ValueList<ProcessElementEntry> ElementsWithId(string id)
    {
        SerializationCompat.ThrowIfNull(id, nameof(id));
        return _elementsById.TryGetValue(id, out ValueList<ProcessElementEntry> list) ? list : [];
    }

    /// <summary>Whether any direct child element of the process has <paramref name="id"/>.</summary>
    public bool ContainsElementId(string id)
    {
        SerializationCompat.ThrowIfNull(id, nameof(id));
        return _elementsById.ContainsKey(id);
    }

    /// <summary>Gets the first parsed task with <paramref name="id"/>.</summary>
    public bool TryGetTask(string id, [NotNullWhen(true)] out Task? task)
    {
        SerializationCompat.ThrowIfNull(id, nameof(id));
        return _tasksById.TryGetValue(id, out task);
    }

    /// <summary>Gets the first parsed exclusive gateway with <paramref name="id"/>.</summary>
    public bool TryGetExclusiveGateway(string id, [NotNullWhen(true)] out Gateway? gateway)
    {
        SerializationCompat.ThrowIfNull(id, nameof(id));
        return _gatewaysById.TryGetValue(id, out gateway);
    }

    /// <summary>Parsed sequence flows leaving <paramref name="elementId"/>, in document order.</summary>
    public ValueList<Flow> OutgoingFlows(string elementId)
    {
        SerializationCompat.ThrowIfNull(elementId, nameof(elementId));
        return _outgoingBySource.TryGetValue(elementId, out ValueList<Flow> list) ? list : [];
    }

    /// <summary>Parsed sequence flows entering <paramref name="elementId"/>, in document order.</summary>
    public ValueList<Flow> IncomingFlows(string elementId)
    {
        SerializationCompat.ThrowIfNull(elementId, nameof(elementId));
        return _incomingByTarget.TryGetValue(elementId, out ValueList<Flow> list) ? list : [];
    }

    /// <summary>
    /// Exclusive gateways reachable from <paramref name="startElementId"/> without passing through another kind of
    /// element, in depth-first outgoing-flow order. Empty when <paramref name="startElementId"/> is not a parsed
    /// exclusive gateway.
    /// </summary>
    public ValueList<Gateway> ReachableExclusiveGateways(string startElementId)
    {
        SerializationCompat.ThrowIfNull(startElementId, nameof(startElementId));
        var reached = new List<Gateway>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        CollectGateways(startElementId, visited, reached);
        return [.. reached];
    }

    private void CollectGateways(string elementId, HashSet<string> visited, List<Gateway> reached)
    {
        if (!_gatewaysById.TryGetValue(elementId, out Gateway? gateway) || !visited.Add(elementId))
        {
            return;
        }

        reached.Add(gateway);
        foreach (Flow flow in OutgoingFlows(elementId))
        {
            CollectGateways(flow.Value.Target, visited, reached);
        }
    }

    private static void AddFirst<T>(Dictionary<string, T> map, string key, T value)
    {
#if NET8_0_OR_GREATER
        _ = map.TryAdd(key, value);
#else
        if (!map.ContainsKey(key))
        {
            map.Add(key, value);
        }
#endif
    }

    private static void Add(Dictionary<string, List<Flow>> map, string key, Flow flow)
    {
        if (!map.TryGetValue(key, out List<Flow>? list))
        {
            list = [];
            map.Add(key, list);
        }

        list.Add(flow);
    }

    private static Dictionary<string, ValueList<T>> Freeze<T>(Dictionary<string, List<T>> source)
    {
        var result = new Dictionary<string, ValueList<T>>(source.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, List<T>> pair in source)
        {
            result.Add(pair.Key, [.. pair.Value]);
        }

        return result;
    }

    /// <summary>A parsed task paired with its place in the process document.</summary>
    public sealed record Task
    {
        internal Task(ProcessTaskEntry entry, V9ProcessTask value)
        {
            Entry = entry;
            Value = value;
        }

        /// <summary>Where the task is written in the process document.</summary>
        public ProcessTaskEntry Entry { get; }

        /// <summary>The parsed v9 task.</summary>
        public V9ProcessTask Value { get; }
    }

    /// <summary>A parsed sequence flow paired with its place in the process document.</summary>
    public sealed record Flow
    {
        internal Flow(SequenceFlowEntry entry, V9SequenceFlow value)
        {
            Entry = entry;
            Value = value;
        }

        /// <summary>Where the sequence flow is written in the process document.</summary>
        public SequenceFlowEntry Entry { get; }

        /// <summary>The parsed v9 sequence flow.</summary>
        public V9SequenceFlow Value { get; }
    }

    /// <summary>A parsed exclusive gateway paired with its place in the process document.</summary>
    public sealed record Gateway
    {
        internal Gateway(ExclusiveGatewayEntry entry, V9ExclusiveGateway value)
        {
            Entry = entry;
            Value = value;
        }

        /// <summary>Where the exclusive gateway is written in the process document.</summary>
        public ExclusiveGatewayEntry Entry { get; }

        /// <summary>The parsed v9 exclusive gateway.</summary>
        public V9ExclusiveGateway Value { get; }
    }
}
