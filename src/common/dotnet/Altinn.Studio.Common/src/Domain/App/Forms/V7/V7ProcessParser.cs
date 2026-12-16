using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses tasks and flows of a <see cref="FormsProcessDocument"/> as v7 of the app library read them. It read the task type
/// from an attribute of the task, which no later version reads. A process that was moved to v8 by hand can still
/// have it, and it then says what the task was.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V7ProcessParser
{
    // The namespace v7 had its attributes in. v8 and v9 still read altinn:flowtype of sequence flows in it.
    internal const string Namespace = "http://altinn.no";

    private readonly FormsProcessDocument _document;

    /// <summary>A parser of the tasks and flows of a document.</summary>
    public V7ProcessParser(FormsProcessDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>The task type v7 read for a task, or <c>null</c> when the task has none.</summary>
    public string? TaskType(ProcessTaskEntry task)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _document))
        {
            throw new ArgumentException("The task is not from the document this parser reads.", nameof(task));
        }

        string? type = task.Node.Attribute(Namespace, "tasktype")?.Value.Trim();
        return string.IsNullOrEmpty(type) ? null : type;
    }

    /// <summary>The type attribute on a task, including one left behind when the namespace was changed by hand.</summary>
    public string? TaskTypeAttribute(ProcessTaskEntry task)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        Own(task.Document);
        return task.Element == ProcessTaskElement.Task ? Attribute(task.Node, "tasktype")?.Value : null;
    }

    private static XmlSourceAttribute? Attribute(XmlSourceElement node, string name) =>
        node.Attribute(Namespace, name) ?? node.Attribute(FormsProcess.AltinnNamespace, name);

    /// <summary>Reads a sequence flow with the references needed to follow it through the process.</summary>
    public bool TryParse(
        SequenceFlowEntry flow,
        [NotNullWhen(true)] out V7SequenceFlow? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        Own(flow.Document);
        value = null;
        var id = flow.Node.Attribute("", "id")?.Value;
        var source = flow.Node.Attribute("", "sourceRef")?.Value;
        var target = flow.Node.Attribute("", "targetRef")?.Value;
        if (id is not { Length: > 0 } || source is not { Length: > 0 } || target is not { Length: > 0 })
        {
            string missing =
                string.IsNullOrEmpty(id) ? "id"
                : string.IsNullOrEmpty(source) ? "sourceRef"
                : "targetRef";
            problem = new AppFileProblem(
                AppFileProblemKind.Missing,
                $"/definitions/process/sequenceFlow[{flow.Index + 1}]/@{missing}",
                flow.Range
            );
            return false;
        }
        value = new V7SequenceFlow(id, source, Attribute(flow.Node, "flowtype")?.Value);
        problem = null;
        return true;
    }

    /// <summary>Follows a flow back to a single task through exclusive gateways. Only the immediate gateway can give this flow as its default.</summary>
    public bool TryFindSourceTask(
        SequenceFlowEntry flow,
        [NotNullWhen(true)] out ProcessTaskEntry? task,
        out ExclusiveGatewayEntry? gateway
    )
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        Own(flow.Document);
        task = null;
        gateway = null;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (flow.Node.Attribute("", "sourceRef")?.Value is { } source && visited.Add(source))
        {
            var sources = _document.Elements.Where(e => e.Id == source).Take(2).ToArray();
            if (sources.Length != 1)
                return false;
            var node = sources[0].Node;
            task = _document.Tasks.FirstOrDefault(t => t.Node == node && t.Element == ProcessTaskElement.Task);
            if (task is not null)
                return true;
            var current = _document.ExclusiveGateways.FirstOrDefault(g => g.Node == node);
            if (current is null)
                return false;
            gateway ??= current;
            var incoming = node.Children.Where(c => c.Is(FormsProcess.BpmnNamespace, "incoming")).Take(2).ToArray();
            if (incoming.Length != 1)
                return false;
            var links = _document
                .SequenceFlows.Where(f => f.Node.Attribute("", "id")?.Value == incoming[0].Text)
                .Take(2)
                .ToArray();
            if (links.Length != 1)
                return false;
            flow = links[0];
        }
        return false;
    }

    private void Own(FormsProcessDocument document)
    {
        if (!ReferenceEquals(_document, document))
            throw new ArgumentException("The entry is not from the document this parser reads.", nameof(document));
    }
}

/// <summary>A v7 sequence flow, with the type that determines what happens to the task it leaves.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V7SequenceFlow
{
    internal V7SequenceFlow(string id, string source, string? flowType) =>
        (Id, Source, FlowType) = (id, source, flowType);

    /// <summary>The flow's id.</summary>
    public string Id { get; }

    /// <summary>The id of the element the flow leaves.</summary>
    public string Source { get; }

    /// <summary>The flow type attribute, when present.</summary>
    public string? FlowType { get; }
}
