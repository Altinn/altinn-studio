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

        // The app reads the first of each element, so a second task type is one it does not read.
        XmlSourceElement? found = null;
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

                foreach (XmlSourceElement type in extension.Children)
                {
                    if (!type.Is(FormsProcess.AltinnNamespace, TaskType))
                    {
                        continue;
                    }

                    if (found is not null)
                    {
                        problem = new AppFileProblem(
                            AppFileProblemKind.Repeated,
                            Path(task) + "/" + TaskType,
                            task.Document.Range(type)
                        );
                        return false;
                    }

                    found = type;
                }
            }
        }

        // The app compares the type as it is written, so spaces around it are part of it.
        taskType = string.IsNullOrWhiteSpace(found?.Text) ? null : found?.Text;
        problem = null;
        return true;
    }

    internal static string Path(ProcessTaskEntry task) => "/definitions/process/task[" + (task.Index + 1) + "]";

    // The element that gives the task its type, when it has one.
    internal static XmlSourceElement? TaskTypeElement(ProcessTaskEntry task) =>
        task
            .Node.Child(FormsProcess.BpmnNamespace, ExtensionElements)
            ?.Child(FormsProcess.AltinnNamespace, TaskExtension)
            ?.Child(FormsProcess.AltinnNamespace, TaskType);

    // The single subformPdfConfig element of a task, or null when it has none. Fails when it is written more than once.
    internal static bool TryFindSubformPdfConfig(
        ProcessTaskEntry task,
        out XmlSourceElement? config,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        config = null;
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
                    if (!child.Is(FormsProcess.AltinnNamespace, SubformPdfConfig))
                    {
                        continue;
                    }

                    if (config is not null)
                    {
                        problem = new AppFileProblem(
                            AppFileProblemKind.Repeated,
                            Path(task) + "/" + SubformPdfConfig,
                            task.Document.Range(child)
                        );
                        config = null;
                        return false;
                    }

                    config = child;
                }
            }
        }

        return true;
    }
}
