using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessAdvisories;

/// <summary>
/// Read-only advisory: flags <c>feedback</c> tasks that sit directly behind a service task in
/// process.bpmn (possibly through gateways). In v9 the process parks on a service task while its
/// work is pending and the frontend shows a waiting step automatically, so a trailing feedback
/// task is usually a leftover v8 waiting pattern that now adds a second gate only an authorized
/// out-of-band process/next can clear.
///
/// Not rewritten here: removing a BPMN task is not mechanical (flows, policy rules, ui
/// folders and app code may reference it, and live instances may be parked on it), and the
/// pattern can be legitimate when the feedback task models a separate decision gate (e.g. a
/// service-owner review) rather than the service task's own outcome. Only the app team can tell
/// those apart. Runs after the PDF/eFormidling migrations so service tasks they insert are seen, and after
/// <see cref="ProcessRewiring.FiksArkivFeedbackTaskMigration"/>, which removes the feedback tasks after Fiks Arkiv
/// tasks in the shape Altinn Studio's template made.
///
/// Every feedback task also gets deploy-window advice, since v9 doesn't move an instance on when its
/// eFormidling or Fiks Arkiv receipt arrives. Behind a service task the advice is part of its to-do;
/// otherwise it is a warning, since most such tasks are ended by the service owner's own system and
/// need no change.
/// </summary>
internal sealed class FeedbackAfterServiceTaskAdvisor
{
    private readonly string _projectFolder;
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    public FeedbackAfterServiceTaskAdvisor(string projectFolder)
    {
        _projectFolder = projectFolder;
    }

    /// <summary>
    /// Scans process.bpmn and returns one to-do per feedback task that follows a service task, naming
    /// the task and what to weigh up, and one warning per other feedback task. Every message carries
    /// the deploy-window advice. Never modifies anything - only the app team can decide.
    /// </summary>
    public MigrationResult Analyze()
    {
        var findings = new List<UpgradeFinding>();

        var processFile = UpgradeApp.Find(_projectFolder, AppPaths.Process);
        if (processFile is null)
            return new MigrationResult(findings: findings);

        // Strict decode, same as the process rewriters: refuse non-UTF-8 rather than misread it,
        // and strip the BOM XDocument.Parse rejects.
        if (!AppFileText.TryDecode(File.ReadAllBytes(processFile), out var text, out _))
            throw new InvalidDataException($"Save {processFile} as UTF-8 before upgrading.");
        var doc = XDocument.Parse(text);

        foreach (var process in doc.Root?.Elements().Where(e => e.Name.LocalName == "process") ?? [])
        {
            AnalyzeProcess(process, findings);
        }

        return new MigrationResult(findings: findings);
    }

    private static void AnalyzeProcess(XElement process, List<UpgradeFinding> findings)
    {
        var elementsById = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in process.Elements())
        {
            if (element.Attribute("id")?.Value is { } id)
                elementsById[id] = element;
        }

        var flows = new List<(string Source, string Target)>();
        foreach (var flow in process.Elements().Where(e => e.Name.LocalName == "sequenceFlow"))
        {
            if (flow.Attribute("sourceRef")?.Value is { } source && flow.Attribute("targetRef")?.Value is { } target)
            {
                flows.Add((source, target));
            }
        }

        var feedbackTasks = process
            .Elements()
            .Where(e =>
                e.Name.LocalName == "task"
                && string.Equals(GetAltinnTaskType(e), "feedback", StringComparison.OrdinalIgnoreCase)
            )
            .Select(e => e.Attribute("id")?.Value)
            .OfType<string>();

        foreach (var feedbackTaskId in feedbackTasks)
        {
            var serviceTaskIds = FindUpstreamServiceTasks(feedbackTaskId, elementsById, flows);
            if (serviceTaskIds.Count == 0)
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "process.feedbackDeployWindow",
                        DeployWindowAdvice(feedbackTaskId),
                        [new UpgradeEvidence(AppPaths.Process, 0, feedbackTaskId)]
                    )
                );
                continue;
            }

            foreach (var serviceTaskId in serviceTaskIds)
            {
                var serviceTaskType = elementsById.TryGetValue(serviceTaskId, out var serviceTask)
                    ? GetAltinnTaskType(serviceTask)
                    : null;

                // Not a "may be redundant" case: in v8 the feedback task held the instance until the
                // receipt arrived, and v8 moved it on then. The v9 service task waits for the receipt
                // itself and nothing moves the instance on afterwards, so the feedback task strands it.
                var sender = ReceiptSender(serviceTaskType);
                var message = sender is not null
                    ? $"Remove the feedback task '{feedbackTaskId}' after the {sender} service task "
                        + $"'{serviceTaskId}'. In v8 it held the instance until the receipt arrived. In v9 the "
                        + "service task waits for the receipt itself, and nothing moves an instance on from the "
                        + "feedback task, so instances would wait there for good. That includes instances already "
                        + "waiting in it when the first v9 version is deployed, so deploy that version at a quiet "
                        + "time, when none is waiting. "
                        + WaitingInstancesQuery(feedbackTaskId)
                        + " To remove it, point the flow that leads to it at the element after it, and delete the "
                        + "task, its outgoing flow and its diagram shape. "
                        + GatewayAfterFeedbackTaskAdvice(serviceTaskType)
                        + "Take the task out of what else refers to it: its id out of the taskIds of its data "
                        + "types, its UI folder, and its policy rules. Delete a data type or a policy rule only "
                        + "if no other task uses it. Keep the task only if it is a step of its own, such as a review "
                        + "by the service owner, "
                        + "that your system ends with process/next."
                    : $"The feedback task '{feedbackTaskId}' follows the service task '{serviceTaskId}'. In v9 "
                        + "the process stays on a service task until its work is done, and the app shows a waiting "
                        + "page meanwhile, so the feedback task may only be v8's way of waiting, and now needs a "
                        + "process/next of its own to end. Remove it if it only waits for the service task; keep "
                        + "it if it is a step of its own, such as a review by the service owner. "
                        + DeployWindowAdvice(feedbackTaskId);

                findings.Add(
                    UpgradeFinding.Manual(
                        sender is null ? "process.reviewFeedback" : "process.removeReceiptWait",
                        message,
                        [
                            new UpgradeEvidence(AppPaths.Process, 0, feedbackTaskId),
                            new UpgradeEvidence(AppPaths.Process, 0, serviceTaskId),
                        ]
                    )
                );
            }
        }
    }

    /// <summary>
    /// What to do with a gateway after a feedback task once the feedback task is gone and the gateway follows the
    /// service task.
    /// </summary>
    private static string GatewayAfterFeedbackTaskAdvice(string? serviceTaskType) =>
        string.Equals(serviceTaskType, "fiksArkiv", StringComparison.OrdinalIgnoreCase)
            ? "A gateway after it goes too if it has only two flows out, one that sends 'reject' to an error step "
                + "that a gateway right after the Fiks Arkiv task sends 'reject' to already, and one for the rest: "
                + "the Fiks Arkiv task now ends with its error action when the archiving fails. Keep a gateway that "
                + "routes on more than that, or that other flows lead to as well, and lead the flow that went to the "
                + "feedback task to it. "
            : "Remove the [\"gatewayAction\"] tests of a gateway after it: after an eFormidling task the action is "
                + "always null. Keep its other conditions, such as one on a form field, and remove the gateway "
                + "itself only if one flow out of it is left with no condition and no other flow leads to it. ";

    private static string? ReceiptSender(string? taskType)
    {
        if (string.Equals(taskType, "eFormidling", StringComparison.OrdinalIgnoreCase))
            return "eFormidling";
        if (string.Equals(taskType, "fiksArkiv", StringComparison.OrdinalIgnoreCase))
            return "Fiks Arkiv";
        return null;
    }

    private static string DeployWindowAdvice(string feedbackTaskId) =>
        "Deploy the first v9 version at a quiet time, when no instance is waiting in the feedback task "
        + $"'{feedbackTaskId}' for an eFormidling or Fiks Arkiv receipt: v9 won't move such an instance on when "
        + "its receipt arrives. "
        + WaitingInstancesQuery(feedbackTaskId);

    internal static string WaitingInstancesQuery(string feedbackTaskId) =>
        $"To see which are waiting, search the app's instances in Storage with process.currentTask={feedbackTaskId}.";

    /// <summary>
    /// Walks incoming sequence flows from the given node, looking through gateways, and returns the
    /// ids of any service tasks found as the effective predecessor. Other element kinds (tasks,
    /// events) end their path: a feedback task behind a data task is the normal v8/v9 pattern.
    /// </summary>
    private static List<string> FindUpstreamServiceTasks(
        string startId,
        IReadOnlyDictionary<string, XElement> elementsById,
        IReadOnlyList<(string Source, string Target)> flows
    )
    {
        var hits = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { startId };
        var queue = new Queue<string>();
        queue.Enqueue(startId);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var (source, _) in flows.Where(f => f.Target == current))
            {
                if (!visited.Add(source) || !elementsById.TryGetValue(source, out var sourceElement))
                    continue;

                if (sourceElement.Name.LocalName == "serviceTask")
                {
                    hits.Add(source);
                }
                else if (sourceElement.Name.LocalName.EndsWith("Gateway", StringComparison.OrdinalIgnoreCase))
                {
                    queue.Enqueue(source);
                }
            }
        }

        return hits;
    }

    private static string? GetAltinnTaskType(XElement task) =>
        task.Element(XName.Get("extensionElements", task.Name.NamespaceName))
            ?.Element(_altinnNs + "taskExtension")
            ?.Element(_altinnNs + "taskType")
            ?.Value.Trim();
}
