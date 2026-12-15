using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessAdvisories;

/// <summary>
/// Read-only advisory: names the task types in process.bpmn that no app library implements, so the app does. An
/// instance stores its current task's type, and ending or abandoning the task looks up the implementation by it, so
/// an instance started under v8 cannot finish a task whose class gets another type while it is ported to v9.
/// </summary>
internal static class CustomTaskTypeAdvisor
{
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    /// <summary>
    /// Returns one warning naming every custom task type and the tasks that have it, or nothing when there are none.
    /// </summary>
    public static async Task<MigrationResult> Analyze(string projectFolder)
    {
        var processFile = UpgradeApp.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return new MigrationResult();

        static MigrationResult UnreadableProcess(string reason) =>
            new(
                findings:
                [
                    UpgradeFinding.Manual(
                        "process.unreadableCustomTasks",
                        $"Could not read {AppPaths.ProjectRelative(AppPaths.Process)} ({reason}); skipped the check for custom task types. Fix the file "
                            + "and run the upgrade again.",
                        [new UpgradeEvidence(AppPaths.Process)]
                    ),
                ]
            );

        if (!TextContent.TryDecode(await File.ReadAllBytesAsync(processFile), out var decoded))
            return UnreadableProcess("invalid UTF-8");
        var text = decoded.Value;

        XDocument doc;
        try
        {
            doc = XDocument.Parse(text);
        }
        catch (XmlException ex)
        {
            return UnreadableProcess(ex.Message);
        }

        var tasks = doc
            .Root?.Elements()
            .Where(e => e.Name.LocalName == "process")
            .Elements()
            .SelectMany(task =>
                TaskType(task) is { Length: > 0 } type && !V9BuiltInTaskTypes.IsBuiltIn(type)
                    ? [(Id: task.Attribute("id")?.Value, Type: type)]
                    : Array.Empty<(string? Id, string Type)>()
            )
            .ToArray();
        if (tasks is null or { Length: 0 })
            return new MigrationResult();

        var customTypes = tasks
            .GroupBy(task => task.Type, StringComparer.Ordinal)
            .Select(group =>
            {
                var ids = group.Select(task => task.Id).OfType<string>().ToList();
                return ids.Count == 0 ? $"'{group.Key}'" : $"'{group.Key}' ({string.Join(", ", ids)})";
            });
        var message =
            $"The process uses the custom task type(s) {string.Join(", ", customTypes)}. Instances started under v8 "
            + "store their current task's type, so keep the same Type string when you port each task class to v9, "
            + "or those instances can't finish the task.";
        UpgradeEvidence[] evidence =
        [
            .. tasks.Select(task => new UpgradeEvidence(AppPaths.Process, 0, task.Id ?? task.Type)),
        ];

        return new MigrationResult(findings: [UpgradeFinding.Warning("process.customTaskTypes", message, evidence)]);
    }

    private static string? TaskType(XElement task) =>
        task.Element(XName.Get("extensionElements", task.Name.NamespaceName))
            ?.Element(_altinnNs + "taskExtension")
            ?.Element(_altinnNs + "taskType")
            ?.Value;
}
