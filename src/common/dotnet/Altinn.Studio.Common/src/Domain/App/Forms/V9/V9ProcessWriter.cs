using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes what v9 of the app library reads in a process file, into an <see cref="AppFileEdit"/>. Everything it does
/// not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9ProcessWriter
{
    private const string BpmnPrefix = "bpmn";
    private const string AltinnPrefix = "altinn";

    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V9ProcessWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Gives a task its type, with the elements that hold it when the task has none.</summary>
    public void SetTaskType(ProcessTaskEntry task, string taskType)
    {
        SerializationCompat.ThrowIfNull(taskType, nameof(taskType));
        Own(task);
        if (ProcessTaskParsing.TaskTypeElement(task) is { } written)
        {
            _edit.Xml.SetText(written, taskType);
            return;
        }

        var type = new XmlNewElement(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskType, AltinnPrefix, taskType);
        XmlSourceElement? extensions = task.Node.Child(
            FormsProcess.BpmnNamespace,
            ProcessTaskParsing.ExtensionElements
        );
        if (extensions?.Child(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension) is { } extension)
        {
            _edit.Xml.Append(extension, type);
            return;
        }

        var added = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.TaskExtension,
            AltinnPrefix
        ).With(type);
        if (extensions is not null)
        {
            _edit.Xml.Append(extensions, added);
            return;
        }

        _edit.Xml.Append(
            task.Node,
            new XmlNewElement(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements, BpmnPrefix).With(added)
        );
    }

    /// <summary>Writes a task as the element given. Its id, its attributes and what it holds stay as they are.</summary>
    public void SetElement(ProcessTaskEntry task, ProcessTaskElement element)
    {
        Own(task);
        if (task.Element != element)
        {
            _edit.Xml.Rename(task.Node, element == ProcessTaskElement.ServiceTask ? "serviceTask" : "task");
        }
    }

    /// <summary>
    /// Gives a <c>subformPdf</c> task its <c>subformUiFolder</c>, adding <c>subformPdfConfig</c> and its enclosing
    /// extension elements when the task has none.
    /// </summary>
    public void SetSubformUiFolder(ProcessTaskEntry task, string uiFolder)
    {
        SerializationCompat.ThrowIfNull(uiFolder, nameof(uiFolder));
        Own(task);
        if (!ProcessTaskParsing.TryFindSubformPdfConfig(task, out XmlSourceElement? config, out _))
        {
            throw new InvalidOperationException("subformPdfConfig is written more than once.");
        }

        if (config is not null)
        {
            XmlSourceElement? existing = null;
            foreach (XmlSourceElement child in config.Children)
            {
                if (!child.Is(FormsProcess.AltinnNamespace, ProcessTaskParsing.SubformUiFolder))
                {
                    continue;
                }

                if (existing is not null)
                {
                    throw new InvalidOperationException("subformUiFolder is written more than once.");
                }

                existing = child;
            }

            if (existing is not null)
            {
                _edit.Xml.SetText(existing, uiFolder);
                return;
            }

            _edit.Xml.Append(
                config,
                new XmlNewElement(
                    FormsProcess.AltinnNamespace,
                    ProcessTaskParsing.SubformUiFolder,
                    AltinnPrefix,
                    uiFolder
                )
            );
            return;
        }

        var folder = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.SubformUiFolder,
            AltinnPrefix,
            uiFolder
        );
        var addedConfig = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.SubformPdfConfig,
            AltinnPrefix
        ).With(folder);
        XmlSourceElement? extensions = task.Node.Child(
            FormsProcess.BpmnNamespace,
            ProcessTaskParsing.ExtensionElements
        );
        if (extensions?.Child(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension) is { } extension)
        {
            _edit.Xml.Append(extension, addedConfig);
            return;
        }

        var addedExtension = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.TaskExtension,
            AltinnPrefix
        ).With(addedConfig);
        if (extensions is not null)
        {
            _edit.Xml.Append(extensions, addedExtension);
            return;
        }

        _edit.Xml.Append(
            task.Node,
            new XmlNewElement(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements, BpmnPrefix).With(
                addedExtension
            )
        );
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
