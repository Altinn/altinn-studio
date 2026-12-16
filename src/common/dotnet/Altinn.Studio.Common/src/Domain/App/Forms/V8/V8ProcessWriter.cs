using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes what v8 of the app library reads in a process file, into an <see cref="AppFileEdit"/>. Everything it
/// does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8ProcessWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V8ProcessWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Sets the namespace of the Altinn extensions on the definitions.</summary>
    public bool SetAltinnNamespace()
    {
        var root = ((FormsProcessDocument)_edit.Document).Root;
        if (root.Attribute(XmlSource.XmlnsNamespace, "altinn") is not { Value: V7ProcessParser.Namespace } declaration)
            return false;
        _edit.Xml.SetValue(declaration, FormsProcess.AltinnNamespace);
        return true;
    }

    /// <summary>Sets the task type when given and adds missing actions. Returns the actions added.</summary>
    public ValueList<string> SetTaskExtension(ProcessTaskEntry task, string? taskType, params string[] actions)
    {
        Own(task);
        SerializationCompat.ThrowIfNull(actions, nameof(actions));
        var extension = ProcessTaskParsing.TaskExtensionElement(task);
        // An existing extension can still use the prefix whose declaration is moving to the v8 namespace.
        if (
            extension is null
            && task.Document.Root.Attribute(XmlSource.XmlnsNamespace, "altinn")?.Value == V7ProcessParser.Namespace
        )
        {
            var previous = task
                .Node.Child(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements)
                ?.Child(V7ProcessParser.Namespace, ProcessTaskParsing.TaskExtension);
            if (previous?.Prefix == "altinn")
                extension = previous;
        }
        return ProcessTaskWriting.SetExtension(_edit.Xml, task, extension, taskType, actions);
    }

    /// <summary>Sets the default flow of a gateway unless the process already gives one.</summary>
    public bool TrySetDefault(ExclusiveGatewayEntry gateway, string flowId)
    {
        SerializationCompat.ThrowIfNull(gateway, nameof(gateway));
        SerializationCompat.ThrowIfNull(flowId, nameof(flowId));
        if (!ReferenceEquals(gateway.Document, _edit.Document))
            throw new ArgumentException("The gateway is not from the document being changed.", nameof(gateway));
        if (gateway.Node.Attribute("", "default") is not null)
            return false;
        _edit.Xml.AddAttribute(gateway.Node, "default", flowId);
        return true;
    }

    /// <summary>Gives a sequence flow a condition, replacing any previous expression.</summary>
    public void SetCondition(SequenceFlowEntry flow, string expression)
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        SerializationCompat.ThrowIfNull(expression, nameof(expression));
        if (!ReferenceEquals(flow.Document, _edit.Document))
            throw new ArgumentException("The flow is not from the document being changed.", nameof(flow));
        const string name = "conditionExpression";
        if (flow.Node.Child(FormsProcess.BpmnNamespace, name) is { } written)
            _edit.Xml.SetText(written, expression);
        else
            _edit.Xml.Append(flow.Node, new XmlNewElement(FormsProcess.BpmnNamespace, name, "bpmn", expression));
    }

    /// <summary>Removes <c>subformComponentId</c> from a task's <c>subformPdfConfig</c>, when it has one.</summary>
    public bool RemoveSubformComponentId(ProcessTaskEntry task) =>
        RemoveSubformElement(task, ProcessTaskParsing.SubformComponentId);

    /// <summary>Removes <c>subformDataTypeId</c> from a task's <c>subformPdfConfig</c>, when it has one.</summary>
    public bool RemoveSubformDataTypeId(ProcessTaskEntry task) =>
        RemoveSubformElement(task, ProcessTaskParsing.SubformDataTypeId);

    private bool RemoveSubformElement(ProcessTaskEntry task, string localName)
    {
        Own(task);
        if (!ProcessTaskParsing.TryFindSubformPdfConfig(task, out XmlSourceElement? config, out _))
        {
            throw new InvalidOperationException("subformPdfConfig is written more than once.");
        }

        if (config is null)
        {
            return false;
        }

        XmlSourceElement? found = null;
        foreach (XmlSourceElement child in config.Children)
        {
            if (!child.Is(FormsProcess.AltinnNamespace, localName))
            {
                continue;
            }

            if (found is not null)
            {
                throw new InvalidOperationException($"'{localName}' is written more than once.");
            }

            found = child;
        }

        if (found is null)
        {
            return false;
        }

        _edit.Xml.Remove(found);
        return true;
    }

    private void Own(ProcessTaskEntry task)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _edit.Document))
        {
            throw new ArgumentException("The task is not from the document being changed.", nameof(task));
        }
    }
}
