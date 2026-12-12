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

    private static readonly XNamespace _bpmnNs = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace _altinnNs = "http://altinn.no/process";

    public static async Task<MigrationResult> Migrate(string projectFolder, CandidateWriter edits = default)
    {
        var processFile = AppFiles.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return new MigrationResult();

        string text;
        bool hadBom;
        XDocument document;
        try
        {
            (text, hadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(processFile));
            document = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or XmlException)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "process.unreadableServiceTasks",
                        ProcessReadFailure.From(ex),
                        evidence: [ProcessEvidence.Document]
                    ),
                ]
            );
        }

        var tasks = document
            .Descendants(_bpmnNs + TaskName)
            .Select(task => (Element: task, Type: TaskType(task)))
            .Where(task => task.Type is not null && BuiltInTaskTypes.ServiceTasks.Contains(task.Type))
            .ToList();
        if (tasks.Count == 0)
            return new MigrationResult();

        var sites = tasks
            .Select(task =>
                ProcessEvidence.Task(
                    task.Element.Attribute("id")?.Value,
                    task.Type ?? string.Empty,
                    ((IXmlLineInfo)task.Element).LineNumber
                )
            )
            .ToArray();

        var updated = RenameTags(text, tasks.Select(task => task.Element));
        foreach (var (element, _) in tasks)
            element.Name = _bpmnNs + ServiceTaskName;

        if (updated is null || !XNode.DeepEquals(document, Reparse(updated)))
        {
            return new MigrationResult(
                findings: [UpgradeFinding.Manual("process.renameServiceTasks", evidence: sites)]
            );
        }

        Utf8TextFile.Write(processFile, updated, hadBom, edits);
        return new MigrationResult(findings: [UpgradeFinding.Review("process.renamedServiceTasks", evidence: sites)]);
    }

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
