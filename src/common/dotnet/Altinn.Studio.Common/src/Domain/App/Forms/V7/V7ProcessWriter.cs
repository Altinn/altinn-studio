using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Writes the task and flow attributes of v7.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V7ProcessWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V7ProcessWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Removes the task type attribute.</summary>
    public void RemoveTaskType(ProcessTaskEntry task)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        Remove(task.Document, task.Node, "tasktype");
    }

    /// <summary>Removes the flow type attribute.</summary>
    public void RemoveFlowType(SequenceFlowEntry flow)
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        Remove(flow.Document, flow.Node, "flowtype");
    }

    private void Remove(FormsProcessDocument document, XmlSourceElement node, string name)
    {
        if (!ReferenceEquals(_edit.Document, document))
            throw new ArgumentException("The entry is not from the document being changed.", nameof(document));
        if (node.Attribute(V7ProcessParser.Namespace, name) is { } old)
            _edit.Xml.Remove(old);
        if (node.Attribute(FormsProcess.AltinnNamespace, name) is { } current)
            _edit.Xml.Remove(current);
    }
}
