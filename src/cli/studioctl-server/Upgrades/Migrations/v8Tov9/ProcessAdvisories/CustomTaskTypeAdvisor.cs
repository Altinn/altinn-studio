using System.Text;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessAdvisories;

/// <summary>
/// Read-only advisory: names the task types in process.bpmn that no app library implements, so the app does. An
/// instance stores its current task's type, and ending or abandoning the task looks up the implementation by it, so
/// an instance started under v8 cannot finish a task whose class gets another type while it is ported to v9.
/// </summary>
internal static class CustomTaskTypeAdvisor
{
    private static readonly XNamespace _altinnNs = "http://altinn.no/process";

    /// <summary>
    /// Returns one warning naming every custom task type and the tasks that have it, or nothing when there are none.
    /// </summary>
    public static async Task<MigrationResult> Analyze(string projectFolder)
    {
        var processFile = AppFiles.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return new MigrationResult();

        XDocument doc;
        try
        {
            var (text, _) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(processFile));
            doc = XDocument.Parse(text);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or XmlException)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "process.unreadableCustomTasks",
                        ProcessReadFailure.From(ex),
                        evidence: [ProcessEvidence.Document]
                    ),
                ]
            );
        }

        var tasks = doc
            .Root?.Elements()
            .Where(e => e.Name.LocalName == "process")
            .Elements()
            .Select(task => (Id: task.Attribute("id")?.Value, Type: TaskType(task)))
            .Where(task => !string.IsNullOrEmpty(task.Type) && !IsBuiltIn(task.Type))
            .Select(task => ProcessEvidence.Task(task.Id, task.Type ?? string.Empty))
            .ToArray();
        if (tasks is null or { Length: 0 })
            return new MigrationResult();

        var decision = UpgradeFinding.Decision(
            "process.customTaskTypes",
            "process",
            "retainTaskType",
            UpgradeSeverity.Review,
            UpgradeDisposition.Advisory,
            tasks
        );
        return new MigrationResult(findings: [decision]);
    }

    private static bool IsBuiltIn(string taskType) =>
        BuiltInTaskTypes.ServiceTasks.Contains(taskType)
        || BuiltInTaskTypes.ProcessTasks.Contains(taskType)
        || taskType == BuiltInTaskTypes.NullType;

    private static string? TaskType(XElement task) =>
        task.Element(XName.Get("extensionElements", task.Name.NamespaceName))
            ?.Element(_altinnNs + "taskExtension")
            ?.Element(_altinnNs + "taskType")
            ?.Value;
}
