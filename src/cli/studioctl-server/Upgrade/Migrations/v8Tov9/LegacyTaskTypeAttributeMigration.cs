using System.Text;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Gives each task in process.bpmn without an <c>altinn:taskType</c> one, when an old <c>altinn:tasktype="data"</c>
/// attribute says it is a data task. v8 never read that attribute and ran such a task with no type, which does
/// nothing when the task starts or ends. v9 refuses to start while a task has no type. The data task also does
/// nothing when it starts or ends, so it keeps how the task ran. A task with no type and no such attribute is
/// listed for the developer, since nothing in the process says what it should be.
/// </summary>
internal static class LegacyTaskTypeAttributeMigration
{
    private const string DataTaskType = "data";

    private static readonly XNamespace _bpmnNs = FormsProcess.BpmnNamespace;
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    // The namespace of the old attribute, which v8 and v9 also use for altinn:flowtype on sequence flows.
    private static readonly XName _legacyTaskTypeAttribute = XName.Get("tasktype", "http://altinn.no");

    public static async Task<MigrationResult> Plan(string projectFolder)
    {
        var processFile = UpgradeApp.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return new MigrationResult();

        var process = AppPaths.ProjectRelative(AppPaths.Process);
        if (!AppFile.TryDecodeUtf8(await File.ReadAllBytesAsync(processFile), out var decoded))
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

        var untyped = document
            .Descendants()
            .Where(element => element.Name == _bpmnNs + "task" || element.Name == _bpmnNs + "serviceTask")
            .Where(task => string.IsNullOrWhiteSpace(TaskType(task)))
            .ToList();
        if (untyped.Count == 0)
            return new MigrationResult();

        var findings = new List<UpgradeFinding>();
        var edits = new List<WorkspaceEdit>();
        var dataTasks = untyped.Where(IsLegacyDataTask).ToList();
        var leftUntyped = untyped.Except(dataTasks).ToList();

        if (dataTasks.Count > 0)
        {
            var described = Describe(dataTasks);
            var allTasks = document.Descendants(_bpmnNs + "task").ToList();
            var taskIndexes = dataTasks.Select(task => allTasks.IndexOf(task)).ToList();
            var updated = InsertTaskTypes(text, dataTasks);
            if (updated is null || !IsOnlyTheTaskTypesAdded(text, updated, taskIndexes))
            {
                leftUntyped.AddRange(dataTasks);
            }
            else
            {
                edits.Add(AppFile.ReplaceText(processFile, text, updated, hadBom));
                findings.Add(
                    UpgradeFinding.Warning(
                        "process.legacyDataTaskType",
                        $"Set the task type of task(s) {described} in {process} to data, as their old "
                            + "altinn:tasktype attribute says. v8 ignored that attribute and ran the task with no type, "
                            + "which v9 does not start with. Both do nothing when the task starts or ends. In v9, a user "
                            + "with write access can move an instance on from the task, which v8 refused. Check that "
                            + "data is the type you want.",
                        Sites(dataTasks)
                    )
                );
            }
        }

        if (leftUntyped.Count > 0)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "process.untypedTasks",
                    $"Task(s) {Describe(leftUntyped)} in {process} have no altinn:taskType. v9 does not start while a "
                        + "task has no type. Give each one in its bpmn:extensionElements, for example data for a task "
                        + "where users fill in a form.",
                    Sites(leftUntyped)
                )
            );
        }

        return new MigrationResult(findings: findings, edits: edits);
    }

    private static MigrationResult UnreadableProcess(string process, string reason) =>
        new(
            findings:
            [
                UpgradeFinding.Manual(
                    "process.unreadableTaskTypes",
                    $"Could not read {process} ({reason}); skipped the check for tasks without a task type. Fix "
                        + "the file and run the upgrade again.",
                    [new UpgradeEvidence(AppPaths.Process)]
                ),
            ]
        );

    private static UpgradeEvidence[] Sites(IEnumerable<XElement> tasks) =>
        [
            .. tasks.Select(task => new UpgradeEvidence(
                AppPaths.Process,
                ((IXmlLineInfo)task).LineNumber,
                task.Attribute("id")?.Value ?? ""
            )),
        ];

    private static string? TaskType(XElement task) =>
        task.Element(_bpmnNs + "extensionElements")
            ?.Element(_altinnNs + "taskExtension")
            ?.Element(_altinnNs + "taskType")
            ?.Value;

    /// <summary>
    /// A bpmn:task with the old data attribute and no extension elements, so the inserted ones are its only ones.
    /// </summary>
    private static bool IsLegacyDataTask(XElement task) =>
        task.Name == _bpmnNs + "task"
        && string.Equals(task.Attribute(_legacyTaskTypeAttribute)?.Value.Trim(), DataTaskType, StringComparison.Ordinal)
        && task.Element(_bpmnNs + "extensionElements") is null;

    private static string Describe(IEnumerable<XElement> tasks) =>
        string.Join(", ", tasks.Select(task => $"'{task.Attribute("id")?.Value ?? "<no id>"}'"));

    /// <summary>
    /// Inserts the extension elements that set the data task type just before each task's closing tag, indented
    /// like the task's children, or returns null when a tag is not where the parser placed the element.
    /// </summary>
    private static string? InsertTaskTypes(string text, IEnumerable<XElement> tasks)
    {
        var lineStarts = LineStarts(text);
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var inserts = new List<(int Position, string Text)>();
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
            var bpmnPrefix = qualifiedName.Contains(':', StringComparison.Ordinal)
                ? qualifiedName[..(qualifiedName.IndexOf(':', StringComparison.Ordinal) + 1)]
                : "";

            // A task holds no other task, so the first closing tag of the same name after it is its own. A
            // self-closing task has none and is left for the developer. A look-alike in a comment or CDATA section
            // is caught by the comparison after the edit.
            var closeStart = FindClosingTag(text, qualifiedName, nameEnd);
            if (closeStart < 0)
                return null;

            // Reuse a prefix the file binds to the Altinn process namespace, or bind one on the inserted element.
            var altinnPrefix = task.GetPrefixOfNamespace(_altinnNs);
            var declaration = "";
            if (string.IsNullOrEmpty(altinnPrefix))
            {
                altinnPrefix = "altinn";
                declaration = $" xmlns:altinn=\"{_altinnNs.NamespaceName}\"";
            }

            var lines = new[]
            {
                $"<{bpmnPrefix}extensionElements>",
                $"<{altinnPrefix}:taskExtension{declaration}>",
                $"<{altinnPrefix}:taskType>{DataTaskType}</{altinnPrefix}:taskType>",
                $"</{altinnPrefix}:taskExtension>",
                $"</{bpmnPrefix}extensionElements>",
            };
            int[] depths = [1, 2, 3, 2, 1];

            var closeLineStart = text.LastIndexOfAny(['\n', '\r'], closeStart - 1) + 1;
            var closeIndent = text[closeLineStart..closeStart];
            if (closeIndent.Any(c => !char.IsWhiteSpace(c)))
            {
                // The closing tag shares a line with other content, so the inserted elements do too.
                inserts.Add((closeStart, string.Concat(lines)));
                continue;
            }

            var unit = IndentUnit(text, task, closeIndent, lineStarts);
            var inserted = new StringBuilder();
            for (var i = 0; i < lines.Length; i++)
            {
                inserted.Append(closeIndent);
                inserted.Append(string.Concat(Enumerable.Repeat(unit, depths[i]))).Append(lines[i]).Append(newLine);
            }
            inserts.Add((closeLineStart, inserted.ToString()));
        }

        var result = new StringBuilder(text);
        foreach (var (position, insert) in inserts.OrderByDescending(insert => insert.Position))
        {
            result.Insert(position, insert);
        }
        return result.ToString();
    }

    /// <summary>
    /// The indentation one level deeper than the task's closing tag, read from its first child on a line of its own,
    /// or two spaces when it has none.
    /// </summary>
    private static string IndentUnit(string text, XElement task, string closeIndent, List<int> lineStarts)
    {
        foreach (var child in task.Elements())
        {
            if (child is not IXmlLineInfo { LineNumber: > 0 } lineInfo || lineInfo.LineNumber > lineStarts.Count)
                continue;
            var lineStart = lineStarts[lineInfo.LineNumber - 1];
            var childStart = lineStart + lineInfo.LinePosition - 2;
            if (childStart <= lineStart || childStart > text.Length)
                continue;
            var childIndent = text[lineStart..childStart];
            if (
                childIndent.All(char.IsWhiteSpace)
                && childIndent.Length > closeIndent.Length
                && childIndent.StartsWith(closeIndent, StringComparison.Ordinal)
            )
            {
                return childIndent[closeIndent.Length..];
            }
        }
        return "  ";
    }

    /// <summary>
    /// Whether <paramref name="updated"/> reads as <paramref name="original"/> with only the data task type added to
    /// the tasks at <paramref name="taskIndexes"/>, so the text edit touched nothing else.
    /// </summary>
    private static bool IsOnlyTheTaskTypesAdded(string original, string updated, IReadOnlyList<int> taskIndexes)
    {
        XDocument before;
        XDocument after;
        try
        {
            before = XDocument.Parse(original);
            after = XDocument.Parse(updated);
        }
        catch (XmlException)
        {
            return false;
        }

        var tasks = after.Descendants(_bpmnNs + "task").ToList();
        foreach (var index in taskIndexes)
        {
            if (index >= tasks.Count || tasks[index].Element(_bpmnNs + "extensionElements") is not { } added)
                return false;
            if (
                added.Elements().Count() != 1
                || added.Element(_altinnNs + "taskExtension") is not { } taskExtension
                || taskExtension.Elements().Count() != 1
                || taskExtension.Element(_altinnNs + "taskType")?.Value != DataTaskType
            )
            {
                return false;
            }
            added.Remove();
        }
        return XNode.DeepEquals(before, after);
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
}
