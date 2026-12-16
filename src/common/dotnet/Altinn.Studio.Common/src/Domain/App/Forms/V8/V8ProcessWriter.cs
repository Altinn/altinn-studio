using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Removes from a process file what only v8 of the app library reads, into an <see cref="AppFileEdit"/>. Everything it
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
