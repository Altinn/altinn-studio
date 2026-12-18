using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Says what to do about each feedback task of the process. In v8 a feedback task behind an eFormidling or Fiks Arkiv
/// service task held the instance until the receipt arrived, and v8 moved it on then. In v9 the service task waits for
/// the receipt itself, and nothing moves an instance on from the feedback task. Behind another service task, a
/// feedback task may only be how v8 waited, since v9 stays on a service task until its work is done. Only the app
/// team knows whether the task is a step of its own, and removing a task touches flows, policy, UI and live
/// instances, so nothing is changed here. <see cref="FiksArkivFeedbackTasks"/> has removed the ones in the shape
/// Altinn Studio's template made. Every feedback task also gets the advice to deploy when no instance waits in it,
/// since v9 does not move an instance on when its receipt arrives.
/// </summary>
internal sealed class FeedbackTasksBehindServiceTasks : IMigration
{
    private const string Feedback = "feedback";
    private const string FiksArkiv = "Fiks Arkiv";

    public string Id => "app.feedbackTasksBehindServiceTasks";
    public string Name => "Feedback tasks";
    public string CleanMessage => "No feedback tasks found";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Reads(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Read(process) is not { } file)
                return;

            var v8 = new V8ProcessParser(file.Document);
            var graph = new V9ProcessGraph(file.Document);
            var parsed = new List<(V8ProcessTask Task, Evidence Where)>();
            foreach (var entry in file.Document.Tasks)
            {
                if (v8.TryParse(entry, out var task, out _) && task.TaskType is not null)
                    parsed.Add((task, new Evidence(file.Path, entry.Range.Start.Line, task.Id)));
            }

            var tasks = new Dictionary<string, (V8ProcessTask Task, Evidence Where)>(StringComparer.Ordinal);
            foreach (var task in parsed)
                tasks.TryAdd(task.Task.Id, task);

            var gateways = ProcessTasks.ExclusiveGateways(file.Document);
            foreach (var (feedback, where) in parsed)
            {
                if (feedback.Element != ProcessTaskElement.Task || !feedback.IsTaskType(Feedback))
                    continue;

                var behind = ServiceTasksBefore(feedback.Id, graph, gateways, tasks);
                if (behind.Count == 0)
                {
                    run.Report(Finding.Warning("process.feedbackDeployWindow", DeployWindow(feedback.Id), [where]));
                    continue;
                }

                foreach (var (service, serviceWhere) in behind)
                    run.Report(Behind(feedback.Id, service, [where, serviceWhere]));
            }
        });
    }

    // The service tasks an instance comes to the task from, directly or through exclusive gateways. Any other element
    // ends the way back: a feedback task behind a data task is how both v8 and v9 are meant to be used.
    private static List<(V8ProcessTask Task, Evidence Where)> ServiceTasksBefore(
        string id,
        V9ProcessGraph graph,
        HashSet<string> gateways,
        Dictionary<string, (V8ProcessTask Task, Evidence Where)> tasks
    )
    {
        var found = new List<(V8ProcessTask, Evidence)>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        var next = new Queue<string>([id]);
        while (next.Count > 0)
        {
            foreach (var source in graph.IncomingFlows(next.Dequeue()).Select(flow => flow.Value.Source))
            {
                if (!seen.Add(source))
                    continue;
                if (gateways.Contains(source))
                    next.Enqueue(source);
                else if (tasks.TryGetValue(source, out var task) && task.Task.Element == ProcessTaskElement.ServiceTask)
                    found.Add(task);
            }
        }

        return found;
    }

    private static Finding Behind(string feedback, V8ProcessTask service, ValueList<Evidence> where)
    {
        string? sender = null;
        if (service.IsTaskType("eFormidling"))
            sender = "eFormidling";
        else if (service.IsTaskType("fiksArkiv"))
            sender = FiksArkiv;
        return sender is null
            ? Finding.Manual(
                "process.reviewFeedback",
                $"The feedback task '{feedback}' follows the service task '{service.Id}'. In v9 the process stays on a service task until its work is done, and the app shows a waiting page meanwhile, so the feedback task may only be v8's way of waiting, and now needs a process/next of its own to end. Remove it if it only waits for the service task. Keep it if it is a step of its own, such as a review by the service owner. {DeployWindow(feedback)}",
                where
            )
            : Finding.Manual(
                "process.removeReceiptWait",
                $"Remove the feedback task '{feedback}' after the {sender} service task '{service.Id}'. In v8 it held the instance until the receipt arrived. In v9 the service task waits for the receipt itself, and nothing moves an instance on from the feedback task, so instances would wait there for good. That includes instances already waiting in it when the first v9 version is deployed, so deploy that version at a quiet time, when none is waiting. {WaitingInstances(feedback)} To remove it, point the flow that leads to it at the element after it, and delete the task, its outgoing flow and its diagram shape. {GatewayAfter(sender)} Take the task out of what else refers to it: its id out of the taskIds of its data types, its UI folder, and its policy rules. Delete a data type or a policy rule only if no other task uses it. Keep the task only if it is a step of its own, such as a review by the service owner, that your system ends with process/next.",
                where
            );
    }

    // What to do with a gateway after the feedback task, which follows the service task once the feedback task is gone.
    private static string GatewayAfter(string sender) =>
        sender == FiksArkiv
            ? "A gateway after it goes too if it has only two flows out, one that sends 'reject' to an error step that a gateway right after the Fiks Arkiv task sends 'reject' to already, and one for the rest: the Fiks Arkiv task now ends with its error action when the archiving fails. Keep a gateway that routes on more than that, or that other flows lead to as well, and lead the flow that went to the feedback task to it."
            : "Remove the [\"gatewayAction\"] tests of a gateway after it: after an eFormidling task the action is always null. Keep its other conditions, such as one on a form field, and remove the gateway itself only if one flow out of it is left with no condition and no other flow leads to it.";

    private static string DeployWindow(string feedback) =>
        $"Deploy the first v9 version at a quiet time, when no instance is waiting in the feedback task '{feedback}' for an eFormidling or Fiks Arkiv receipt: v9 does not move such an instance on when its receipt arrives. {WaitingInstances(feedback)}";

    internal static string WaitingInstances(string feedback) =>
        $"To see which are waiting, search the app's instances in Storage with process.currentTask={feedback}.";
}
