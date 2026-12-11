using System.Xml;
using System.Xml.Linq;
using Altinn.App.Analyzers.Utils;

namespace Altinn.App.Analyzers.Process;

/// <summary>
/// Reads <c>config/process/process.bpmn</c> from the analysis's additional files, the way the process analyzers
/// share it.
/// </summary>
internal static class ProcessFile
{
    internal const string RelativePath = "config/process/process.bpmn";

    /// <summary>The namespaces the app runtime binds to when it reads the process.</summary>
    internal static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";

    /// <inheritdoc cref="Bpmn"/>
    internal static readonly XNamespace Altinn = "http://altinn.no/process";

    /// <summary>The element of a task that is not a service task.</summary>
    internal static readonly XName Task = Bpmn + "task";

    /// <summary>The element of a service task.</summary>
    internal static readonly XName ServiceTask = Bpmn + "serviceTask";

    /// <summary>The process the runtime binds: the single one directly under the definitions.</summary>
    internal static readonly XName Process = Bpmn + "process";

    /// <summary>The element where an instance enters the process.</summary>
    internal static readonly XName StartEvent = Bpmn + "startEvent";

    /// <summary>The element where an instance leaves the process.</summary>
    internal static readonly XName EndEvent = Bpmn + "endEvent";

    /// <summary>The element that chooses one of the sequence flows it lists in <c>outgoing</c>.</summary>
    internal static readonly XName ExclusiveGateway = Bpmn + "exclusiveGateway";

    /// <summary>The element that connects the element its <c>sourceRef</c> names to the one its <c>targetRef</c> names.</summary>
    internal static readonly XName SequenceFlow = Bpmn + "sequenceFlow";

    /// <summary>A flow node's reference to a sequence flow that leaves it.</summary>
    internal static readonly XName Outgoing = Bpmn + "outgoing";

    /// <summary>A sequence flow's condition, which an exclusive gateway evaluates to choose the flow.</summary>
    internal static readonly XName ConditionExpression = Bpmn + "conditionExpression";

    /// <summary>The element of a flow node that holds its Altinn extension.</summary>
    internal static readonly XName ExtensionElements = Bpmn + "extensionElements";

    /// <summary>The Altinn extension of a task: its type and configuration.</summary>
    internal static readonly XName TaskExtension = Altinn + "taskExtension";

    /// <summary>The type of a task, which selects the implementation that runs it.</summary>
    internal static readonly XName TaskType = Altinn + "taskType";

    /// <summary>The app's process file; see <see cref="AdditionalFiles.Single"/>.</summary>
    internal static AdditionalText? FindSingle(ImmutableArray<AdditionalText> additionalFiles) =>
        AdditionalFiles.Single(
            additionalFiles,
            file => NormalizedPath(file).EndsWith(RelativePath, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>
    /// The process file's text and its document with line info, or null when it cannot be read or is not valid
    /// XML. There is nothing to reason about then; the app itself fails to load the process at startup.
    /// </summary>
    internal static (string Content, XDocument Document)? TryParse(AdditionalText processFile, CancellationToken token)
    {
        var content = processFile.GetText(token)?.ToString();
        if (content is null)
        {
            return null;
        }

        try
        {
            return (content, XDocument.Parse(content, LoadOptions.SetLineInfo));
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// The process the runtime binds, or null when the definitions hold none or more than one. With more than one,
    /// which the runtime reads is not worth guessing at.
    /// </summary>
    internal static XElement? SingleProcess(XDocument document)
    {
        var processes = document.Root?.Elements(Process).ToList();
        return processes is { Count: 1 } ? processes[0] : null;
    }

    /// <summary>
    /// The ids of the tasks the runtime reads: the <c>bpmn:task</c> and <c>bpmn:serviceTask</c> elements directly in
    /// the process (Process in Altinn.App.Core), in document order.
    /// </summary>
    internal static IEnumerable<string> TaskIds(XElement process) =>
        process
            .Elements()
            .Where(element => element.Name == Task || element.Name == ServiceTask)
            .Select(element => element.Attribute("id")?.Value)
            .OfType<string>()
            .Where(id => id.Length > 0);

    /// <summary>
    /// Completes a sentence that says a reference names <paramref name="taskId"/>, which is not one of the
    /// <see cref="TaskIds"/>: what the id is instead.
    /// </summary>
    internal static string WhyNotATask(XElement process, string? taskId)
    {
        if (taskId is null)
        {
            return "null names no task";
        }

        if (taskId.Length == 0)
        {
            return "no task has an empty id";
        }

        var other = process.Descendants().FirstOrDefault(e => e.Attribute("id")?.Value == taskId);
        if (other is null || other.Name.Namespace != Bpmn)
        {
            return "process.bpmn has no task with that id";
        }

        // The runtime reads only the elements directly in the process, and every task there is a task id already, so
        // this one is nested.
        if ((other.Name == Task || other.Name == ServiceTask) && other.Parent is { Name: var parent })
        {
            var parentName = parent.Namespace == Bpmn ? $"bpmn:{parent.LocalName}" : parent.LocalName;
            return $"'{taskId}' is a <bpmn:{other.Name.LocalName}> inside a <{parentName}> in process.bpmn, which the "
                + "app does not run";
        }

        return $"'{taskId}' is a <bpmn:{other.Name.LocalName}> in process.bpmn, not a task";
    }

    /// <summary>
    /// The task an <c>altinn:taskType</c> belongs to: the nearest enclosing <c>bpmn:task</c> or
    /// <c>bpmn:serviceTask</c>. Those are the only two elements that can carry a task extension (see
    /// <c>Process.cs</c> in Altinn.App.Core, which models the process's element set).
    /// </summary>
    internal static XElement? FindHostingTask(XElement taskType) =>
        taskType.Ancestors().FirstOrDefault(a => a.Name == Task || a.Name == ServiceTask);

    /// <summary>
    /// A task's actions as XmlSerializer reads them: the <c>altinn:action</c> items of every <c>altinn:actions</c>,
    /// joined (AltinnTaskExtension).
    /// </summary>
    internal static IEnumerable<XElement> Actions(XElement taskExtension) =>
        taskExtension.Elements(Altinn + "actions").Elements(Altinn + "action");

    /// <summary>
    /// Whether a task lists the sign action. The app frontend offers it only in a task that does
    /// (ProcessStateEnricher passes the listed actions on as the task's user actions, and the signing component looks
    /// 'sign' up exactly), so through the app, nobody signs in any other task.
    /// </summary>
    internal static bool ListsSignAction(XElement taskExtension) =>
        Actions(taskExtension).Any(action => action.Value == "sign");

    /// <summary>
    /// How a message names an element in the Altinn namespace, and, joined, the path to one in a task's
    /// configuration: <c>&lt;altinn:signatureConfig&gt;&lt;altinn:signatureDataType&gt;</c>.
    /// </summary>
    internal static string Tag(string name) => $"<altinn:{name}>";

    internal static string NormalizedPath(AdditionalText file) => file.Path.Replace('\\', '/');
}
