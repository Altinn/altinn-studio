using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9.EFormidlingServiceTaskMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessRewiring;

/// <summary>
/// Removes an exclusive gateway that routes on <c>["gatewayAction"]</c> right after a pdf, subformPdf or eFormidling
/// service task, which v9 does not build with (ALTINNAPP1030).
///
/// In v8 such a gateway saw <c>reject</c> only when a user rejected out of a failed service task. In v9 those tasks end
/// with no action and a failed service task can only be retried, so the <c>reject</c> branch is never taken and the
/// other one always is. A gateway with just those two branches is removed, and the service task leads straight to
/// where the other branch went. Any other gateway is left for the developer, who knows which branch the task belongs
/// on. So is a gateway after a task the upgrade inserted, on this run or an earlier one: it was written for the user
/// task before it, where its <c>reject</c> branch is the user's choice.
/// </summary>
internal static class GatewayActionGatewayMigration
{
    private static readonly HashSet<string> _typesWithoutAction = new(StringComparer.Ordinal)
    {
        "pdf",
        "subformPdf",
        "eFormidling",
    };

    public static MigrationResult Plan(string projectFolder)
    {
        var findings = new List<UpgradeFinding>();
        var (process, problem) = ProcessXml.Load(projectFolder);
        if (process is null)
        {
            if (problem is not null)
                findings.Add(
                    UpgradeFinding.Manual(
                        "process.gatewayActionGateway.manual",
                        $"{problem}; skipped checking the gateways after service tasks. " + FixByHand,
                        [new UpgradeEvidence(AppPaths.Process)]
                    )
                );
            return new MigrationResult(findings: findings);
        }

        var removed = new List<string>();
        var removedGateways = new List<string>();
        var reported = new HashSet<string?>(StringComparer.Ordinal);
        var todos = new List<string>();
        string? saveProblem = null;
        // Removing a gateway can put another one right after the service task, so look again until nothing changes.
        while (FindGateway(process, reported) is { } found)
        {
            var gatewayId = ProcessXml.Id(found.Gateway);
            if (TryRemove(process, found, out var removal))
            {
                removedGateways.Add($"'{gatewayId}'");
                (var next, saveProblem) = process.Commit();
                if (next is null)
                    break;
                process = next;
                removed.Add(removal);
                // The removal changed the flows around the gateways left, so each is looked at again.
                reported.Clear();
                todos.Clear();
                continue;
            }

            reported.Add(gatewayId);
            if (found.InsertedAfter is { } userTask)
            {
                todos.Add(
                    $"The exclusive gateway '{gatewayId}' routes on [\"gatewayAction\"] right after the "
                        + $"{found.Type} service task '{ProcessXml.Id(found.Task)}', which the upgrade inserted after "
                        + $"'{userTask}'. The gateway was written for '{userTask}', where a user chose its branch, and "
                        + "in v9 the service task ends with no action, so the app does not build (ALTINNAPP1030). "
                        + "Move the service task onto the branch that needs it, after the gateway."
                );
                continue;
            }

            todos.Add(
                $"The exclusive gateway '{gatewayId}' routes on [\"gatewayAction\"] right after the "
                    + $"{found.Type} service task '{ProcessXml.Id(found.Task)}'. In v9 that task ends with no action, "
                    + "so [\"gatewayAction\"] is always null there, and the app does not build (ALTINNAPP1030). The "
                    + "upgrade removes such a gateway only when it has a 'reject' branch and one other branch. Move "
                    + "the service task onto the branch that needs it, or remove the gateway if it only took the user "
                    + "back from a failed service task."
            );
        }

        foreach (var todo in todos)
            findings.Add(
                UpgradeFinding.Manual(
                    "process.gatewayActionGateway.manual",
                    todo,
                    [new UpgradeEvidence(AppPaths.Process)]
                )
            );

        if (saveProblem is not null)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "process.gatewayActionGateway.manual",
                    $"{saveProblem}; left it unchanged. Remove the gateways {string.Join(", ", removedGateways)} by "
                        + "hand: "
                        + FixByHand,
                    [new UpgradeEvidence(AppPaths.Process)]
                )
            );
            return new MigrationResult(findings: findings);
        }

        if (removed.Count == 0)
            return new MigrationResult(findings: findings);

        var edit = process.PlanEdit();
        foreach (var removal in removed)
            findings.Add(
                UpgradeFinding.Warning(
                    "process.gatewayActionGateway.removed",
                    removal,
                    [new UpgradeEvidence(AppPaths.Process)]
                )
            );
        return new MigrationResult(findings: findings, edits: [edit]);
    }

    private const string FixByHand =
        "An exclusive gateway that routes on [\"gatewayAction\"] right after a pdf, subformPdf or eFormidling service "
        + "task fails the build (ALTINNAPP1030).";

    private static (XElement Task, string Type, XElement Flow, XElement Gateway, string? InsertedAfter)? FindGateway(
        ProcessXml process,
        HashSet<string?> reported
    )
    {
        foreach (var task in process.ServiceTasks())
        {
            if (ProcessXml.TaskType(task) is not { } type || !_typesWithoutAction.Contains(type))
                continue;
            foreach (var flow in process.Outgoing(task))
            {
                if (
                    process.Target(flow) is { } gateway
                    && ProcessXml.IsExclusiveGateway(gateway)
                    && !reported.Contains(ProcessXml.Id(gateway))
                    && process.RoutesOnGatewayAction(gateway)
                )
                    return (task, type, flow, gateway, InsertedAfter(process, task, type));
            }
        }

        return null;
    }

    /// <summary>
    /// The task the upgrade inserted <paramref name="task"/> after, or null: by the id it gives the tasks it inserts,
    /// and by where it puts them, right after that task, after the gateway right after it, or after another task it
    /// inserted for it, as an eFormidling task after a pdf task. The two tell them apart on a later run too, when they
    /// are in the process the step reads.
    /// </summary>
    private static string? InsertedAfter(ProcessXml process, XElement task, string type)
    {
        var id = ProcessXml.Id(task) ?? "";
        foreach (var element in process.Process.Elements())
        {
            if (ProcessXml.Id(element) is not { } other || other == id)
                continue;
            if (InsertedTaskId(type, other) == id && Follows(process, task, other, []))
                return other;
        }
        return null;
    }

    private static string? InsertedTaskId(string type, string taskId) =>
        type switch
        {
            "pdf" => PdfProcessRewriter.PdfTaskIdFor(taskId),
            "eFormidling" => EFormidlingProcessRewriter.EFormidlingTaskIdFor(taskId),
            _ => null,
        };

    private static bool Follows(ProcessXml process, XElement task, string previous, HashSet<string> seen)
    {
        if (!seen.Add(ProcessXml.Id(task) ?? ""))
            return false;
        foreach (var source in process.Incoming(task).Select(flow => flow.Attribute("sourceRef")?.Value))
        {
            if (source == previous)
                return true;
            if (process.Process.Elements().FirstOrDefault(e => ProcessXml.Id(e) == source) is not { } element)
                continue;
            if (
                ProcessXml.IsExclusiveGateway(element)
                && process.Incoming(element).Any(flow => flow.Attribute("sourceRef")?.Value == previous)
            )
                return true;
            if (
                ProcessXml.TaskType(element) is { } sourceType
                && InsertedTaskId(sourceType, previous) == source
                && Follows(process, element, previous, seen)
            )
                return true;
        }
        return false;
    }

    private static bool TryRemove(
        ProcessXml process,
        (XElement Task, string Type, XElement Flow, XElement Gateway, string? InsertedAfter) found,
        out string removal
    )
    {
        removal = "";
        var (task, type, flow, gateway, insertedAfter) = found;
        if (insertedAfter is not null)
            return false;
        var outgoing = process.Outgoing(gateway);
        if (process.Incoming(gateway) is not [var only] || only != flow || outgoing.Count != 2)
            return false;

        var reject = outgoing.Find(f => ProcessXml.Test(gateway, f) == ActionTest.Reject);
        var other = outgoing.Find(f => f != reject);
        if (
            reject is null
            || other is null
            || ProcessXml.Test(gateway, other) is not (ActionTest.NotReject or ActionTest.Otherwise)
            || process.Target(other) is not { } next
            || next == gateway
            || process.IsReferencedBesideFlows([gateway, other, reject])
        )
            return false;

        var rejectTarget = process.Target(reject);
        var rejectTargetId = reject.Attribute("targetRef")?.Value;
        process.Retarget(flow, other);
        process.Unlist(rejectTarget, "incoming", ProcessXml.Id(reject));
        process.Remove(gateway, other, reject);

        removal =
            $"Removed the exclusive gateway '{ProcessXml.Id(gateway)}' after the {type} service task "
            + $"'{ProcessXml.Id(task)}' in {ProcessXml.ProcessPath}, and its 'reject' branch to '{rejectTargetId}'. "
            + "The service task now leads "
            + $"straight to '{ProcessXml.Id(next)}'. In v8 the 'reject' branch let a user leave a failed service task; "
            + "in v9 a failed service task is retried instead, and the app does not build with the gateway "
            + "(ALTINNAPP1030).";
        if (rejectTarget is not null && process.Incoming(rejectTarget).Count == 0)
            removal +=
                $" Nothing leads to '{rejectTargetId}' any more: remove it if it was only there for " + "that branch.";
        return true;
    }
}
