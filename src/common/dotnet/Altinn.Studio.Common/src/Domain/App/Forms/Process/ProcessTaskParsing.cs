using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

// What the parsers of v8 and v9 do the same way for a task.
internal static class ProcessTaskParsing
{
    internal const string ExtensionElements = "extensionElements";
    internal const string TaskExtension = "taskExtension";
    internal const string TaskType = "taskType";
    internal const string SubformPdfConfig = "subformPdfConfig";
    internal const string SubformComponentId = "subformComponentId";
    internal const string SubformDataTypeId = "subformDataTypeId";
    internal const string SubformUiFolder = "subformUiFolder";
    internal const string SignatureConfig = "signatureConfig";
    internal const string SignatureDataType = "signatureDataType";
    internal const string SigneeStatesDataType = "signeeStatesDataTypeId";
    internal const string SigneeProvider = "signeeProviderId";
    internal const string RunDefaultValidator = "runDefaultValidator";

    // The id, which a task must have, and the task type it is given, or null when it is given none or only spaces.
    internal static bool TryParse(
        ProcessTaskEntry task,
        [NotNullWhen(true)] out string? id,
        out string? taskType,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        taskType = null;
        id = task.Node.Attribute(string.Empty, "id")?.Value;
        if (id is null || id.Length == 0)
        {
            id = null;
            problem = new AppFileProblem(AppFileProblemKind.Missing, Path(task) + "/@id", task.Range);
            return false;
        }

        if (!TryFindExtensionChild(task, TaskType, out var found, out problem))
            return false;
        // The app compares the type as it is written, so spaces around it are part of it.
        taskType = string.IsNullOrWhiteSpace(found?.Text) ? null : found?.Text;
        problem = null;
        return true;
    }

    internal static string Path(ProcessTaskEntry task) => "/definitions/process/task[" + (task.Index + 1) + "]";

    // The extension that holds a task's type and actions.
    internal static XmlSourceElement? TaskExtensionElement(ProcessTaskEntry task) =>
        task
            .Node.Child(FormsProcess.BpmnNamespace, ExtensionElements)
            ?.Child(FormsProcess.AltinnNamespace, TaskExtension);

    internal static bool TryFindExtensionChild(
        ProcessTaskEntry task,
        string name,
        out XmlSourceElement? found,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        found = null;
        problem = null;
        foreach (XmlSourceElement extensions in task.Node.Children)
        {
            if (!extensions.Is(FormsProcess.BpmnNamespace, ExtensionElements))
            {
                continue;
            }

            foreach (XmlSourceElement extension in extensions.Children)
            {
                if (!extension.Is(FormsProcess.AltinnNamespace, TaskExtension))
                {
                    continue;
                }

                foreach (XmlSourceElement child in extension.Children)
                {
                    if (!child.Is(FormsProcess.AltinnNamespace, name))
                    {
                        continue;
                    }

                    if (found is not null)
                    {
                        problem = new AppFileProblem(
                            AppFileProblemKind.Repeated,
                            Path(task) + "/" + name,
                            task.Document.Range(child)
                        );
                        found = null;
                        return false;
                    }

                    found = child;
                }
            }
        }

        return true;
    }

    internal static bool TryFindChild(
        XmlSourceElement config,
        string name,
        out XmlSourceElement? found,
        [NotNullWhen(false)] out XmlSourceElement? repeated
    )
    {
        found = null;
        foreach (var child in config.Children)
        {
            if (!child.Is(FormsProcess.AltinnNamespace, name))
                continue;
            if (found is not null)
            {
                repeated = child;
                return false;
            }
            found = child;
        }
        repeated = null;
        return true;
    }
}
