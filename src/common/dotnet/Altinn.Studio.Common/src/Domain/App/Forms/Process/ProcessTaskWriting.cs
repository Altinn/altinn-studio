using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

// A task has one extension, even when its type and several actions are added together.
internal static class ProcessTaskWriting
{
    internal static ValueList<string> SetExtension(
        XmlSourceEdit edit,
        ProcessTaskEntry task,
        XmlSourceElement? extension,
        string? taskType,
        string[] actions
    )
    {
        var extensions = task.Node.Child(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements);
        var additions = new List<XmlNewElement>();
        if (taskType is not null)
        {
            if (extension?.Child(extension.NamespaceUri, ProcessTaskParsing.TaskType) is { } written)
                edit.SetText(written, taskType);
            else
                additions.Add(Altinn(ProcessTaskParsing.TaskType, taskType));
        }

        var existing = extension?.Child(extension.NamespaceUri, "actions");
        ValueList<string> missing =
        [
            .. actions.Distinct().Where(name => existing?.Children.Any(child => child.Text == name) != true),
        ];
        if (missing.Count > 0)
        {
            var elements = missing.Select(name => Altinn("action", name)).ToArray();
            if (existing is not null)
                edit.Append(existing, elements);
            else
            {
                var list = Altinn("actions");
                list.Children.AddRange(elements);
                additions.Add(list);
            }
        }
        if (additions.Count == 0)
            return missing;
        if (extension is not null)
        {
            edit.Append(extension, [.. additions]);
            return missing;
        }
        var added = Altinn(ProcessTaskParsing.TaskExtension);
        added.Children.AddRange(additions);
        if (extensions is not null)
            edit.Append(extensions, added);
        else
            edit.Append(
                task.Node,
                new XmlNewElement(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements, "bpmn").With(added)
            );
        return missing;
    }

    private static XmlNewElement Altinn(string name, string? text = null) =>
        new(FormsProcess.AltinnNamespace, name, "altinn", text);
}
