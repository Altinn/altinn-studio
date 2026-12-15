using System.Text;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Changes every <c>bpmn:task</c> element in process.bpmn whose <c>altinn:taskType</c> is a built-in service task
/// type into a <c>bpmn:serviceTask</c>, the element v9 requires for those types: the build reports
/// <c>ALTINNAPP1003</c> and the app refuses to start otherwise. Only the tag names change, so the id, attributes,
/// children and the diagram, which refers to the task by id, stay as written. A custom task type is left alone,
/// since the process does not say whether the app implements it as a service task.
/// </summary>
internal static class ServiceTaskElementMigration
{
    private const string TaskName = "task";
    private const string ServiceTaskName = "serviceTask";

    private static readonly XNamespace _bpmnNs = FormsProcess.BpmnNamespace;
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    public static async Task<MigrationResult> Plan(UpgradeApp app, CancellationToken token = default)
    {
        var processFile = await app.Read(app.InApp(AppPaths.ProjectRelative(AppPaths.Process)), token);
        if (processFile is null)
            return new MigrationResult();

        var process = AppPaths.ProjectRelative(AppPaths.Process);
        if (!processFile.TryDecodeUtf8(out var decoded))
            return UnreadableProcess(process, "invalid UTF-8");

        var (text, hadBom) = decoded;
        XDocument document;
        try
        {
            document = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            return UnreadableProcess(process, ex.Message);
        }

        var tasks = document
            .Descendants(_bpmnNs + TaskName)
            .Select(task => (Element: task, Type: TaskType(task)))
            .Where(task => task.Type is not null && V9BuiltInTaskTypes.ServiceTasks.Contains(task.Type))
            .ToList();
        if (tasks.Count == 0)
            return new MigrationResult();

        var names = string.Join(
            ", ",
            tasks.Select(task => $"'{task.Element.Attribute("id")?.Value ?? "<no id>"}' ({task.Type})")
        );
        var sites = tasks
            .Select(task =>
                UpgradeEvidence.File(
                    AppPaths.Process,
                    ((IXmlLineInfo)task.Element).LineNumber,
                    task.Element.Attribute("id")?.Value ?? ""
                )
            )
            .ToArray();

        var updated = RenameTags(text, tasks.Select(task => task.Element));
        foreach (var (element, _) in tasks)
            element.Name = _bpmnNs + ServiceTaskName;

        if (updated is null || !XNode.DeepEquals(document, Reparse(updated)))
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "process.renameServiceTasks",
                        $"Could not change task(s) {names} in {process} safely; left the file unchanged. Change "
                            + "each from bpmn:task to bpmn:serviceTask by hand: v9 does not build or start while a built-in "
                            + "service task type is on a bpmn:task element.",
                        sites
                    ),
                ]
            );
        }

        return new MigrationResult(
            findings:
            [
                UpgradeFinding.Warning(
                    "process.renamedServiceTasks",
                    $"Changed task(s) {names} in {process} from bpmn:task to bpmn:serviceTask, the element v9 "
                        + "requires for a built-in service task type.",
                    sites
                ),
            ],
            edits: [AppFile.ReplaceText(processFile.Path, text, updated, hadBom)]
        );
    }

    private static MigrationResult UnreadableProcess(string process, string reason) =>
        new(
            findings:
            [
                UpgradeFinding.Manual(
                    "process.unreadableServiceTasks",
                    $"Could not read {process} ({reason}); skipped changing built-in service task types on "
                        + "bpmn:task elements to bpmn:serviceTask. Fix the file and run the upgrade again.",
                    [UpgradeEvidence.File(AppPaths.Process)]
                ),
            ]
        );

    private static string? TaskType(XElement task) =>
        task.Element(_bpmnNs + "extensionElements")
            ?.Element(_altinnNs + "taskExtension")
            ?.Element(_altinnNs + "taskType")
            ?.Value;

    /// <summary>
    /// Renames the opening and closing tag of each task in <paramref name="text"/>, keeping its prefix, or returns
    /// null when a tag is not where the parser placed the element.
    /// </summary>
    private static string? RenameTags(string text, IEnumerable<XElement> tasks)
    {
        var lineStarts = LineStarts(text);
        var renames = new List<int>();
        foreach (var task in tasks)
        {
            if (task is not IXmlLineInfo { LineNumber: > 0 } lineInfo || lineInfo.LineNumber > lineStarts.Count)
                return null;

            // The reader places an element at the first character of its name, just after the '<'.
            var nameStart = lineStarts[lineInfo.LineNumber - 1] + lineInfo.LinePosition - 1;
            if (nameStart < 1 || nameStart >= text.Length || text[nameStart - 1] != '<')
                return null;

            var nameEnd = nameStart;
            while (nameEnd < text.Length && !char.IsWhiteSpace(text[nameEnd]) && text[nameEnd] is not ('/' or '>'))
                nameEnd++;
            var qualifiedName = text[nameStart..nameEnd];
            if (qualifiedName != TaskName && !qualifiedName.EndsWith(":" + TaskName, StringComparison.Ordinal))
                return null;

            // A task holds no other task, so the first closing tag of the same name after it is its own. A
            // look-alike in a comment or CDATA section is caught by the comparison after the edit.
            var closeStart = FindClosingTag(text, qualifiedName, nameEnd);
            if (closeStart < 0)
                return null;

            renames.Add(nameEnd - TaskName.Length);
            renames.Add(closeStart + 2 + qualifiedName.Length - TaskName.Length);
        }

        var result = new StringBuilder(text);
        foreach (var start in renames.OrderDescending())
        {
            result.Remove(start, TaskName.Length).Insert(start, ServiceTaskName);
        }
        return result.ToString();
    }

    private static int FindClosingTag(string text, string qualifiedName, int from)
    {
        var closing = "</" + qualifiedName;
        for (
            var index = text.IndexOf(closing, from, StringComparison.Ordinal);
            index >= 0;
            index = text.IndexOf(closing, index + 1, StringComparison.Ordinal)
        )
        {
            var after = index + closing.Length;
            if (after < text.Length && (char.IsWhiteSpace(text[after]) || text[after] == '>'))
                return index;
        }
        return -1;
    }

    /// <summary>
    /// The offset of each line, counting line breaks the way the XML reader does: <c>\r\n</c>, <c>\n</c> or a
    /// lone <c>\r</c>.
    /// </summary>
    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
                starts.Add(i + 1);
        }
        return starts;
    }

    private static XDocument? Reparse(string text)
    {
        try
        {
            return XDocument.Parse(text, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
