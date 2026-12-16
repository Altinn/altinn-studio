using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says what to do about each feedback task of the process. In v8 a feedback task behind an eFormidling or Fiks Arkiv
/// service task held the instance until the receipt arrived, and v8 moved it on then. In v9 the service task waits for
/// the receipt itself, and nothing moves an instance on from the feedback task. Behind another service task, a
/// feedback task may only be how v8 waited, since v9 stays on a service task until its work is done. Only the app
/// team knows whether the task is a step of its own, and removing a task touches flows, policy, UI and live
/// instances, so nothing is changed. Every feedback task also gets the advice to deploy when no instance waits in it,
/// since v9 does not move an instance on when its receipt arrives.
/// </summary>
internal sealed class FeedbackTasksBehindServiceTasks : IMigration
{
    private const string Feedback = "feedback";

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
            var v9 = new V9ProcessParser(file.Document);
            var parsed = new List<(V8ProcessTask Task, Evidence Where)>();
            foreach (var entry in file.Document.Tasks)
            {
                if (v8.TryParse(entry, out var task, out _) && task.TaskType is not null)
                    parsed.Add((task, new Evidence(file.Path, entry.Range.Start.Line, task.Id)));
            }

            var tasks = new Dictionary<string, (V8ProcessTask Task, Evidence Where)>(StringComparer.Ordinal);
            foreach (var task in parsed)
                tasks.TryAdd(task.Task.Id, task);

            var gateways = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in file.Document.ExclusiveGateways)
            {
                if (v9.TryParse(entry, out var gateway, out _))
                    gateways.Add(gateway.Id);
            }

            var flows = new List<V9SequenceFlow>();
            foreach (var entry in file.Document.SequenceFlows)
            {
                if (v9.TryParse(entry, out var flow, out _))
                    flows.Add(flow);
            }

            var into = flows.ToLookup(flow => flow.Target, flow => flow.Source, StringComparer.Ordinal);
            foreach (var (feedback, where) in parsed)
            {
                if (feedback.Element != ProcessTaskElement.Task || !feedback.IsTaskType(Feedback))
                    continue;

                var behind = ServiceTasksBefore(feedback.Id, into, gateways, tasks);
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
        ILookup<string, string> into,
        HashSet<string> gateways,
        Dictionary<string, (V8ProcessTask Task, Evidence Where)> tasks
    )
    {
        var found = new List<(V8ProcessTask, Evidence)>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        var next = new Queue<string>([id]);
        while (next.Count > 0)
        {
            foreach (var source in into[next.Dequeue()])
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
            sender = "Fiks Arkiv";
        return sender is null
            ? Finding.Manual(
                "process.reviewFeedback",
                $"The feedback task '{feedback}' follows the service task '{service.Id}'. In v9 the process stays on a service task until its work is done, and the app shows a waiting page meanwhile, so the feedback task may only be v8's way of waiting, and now needs a process/next of its own to end. Remove it if it only waits for the service task. Keep it if it is a step of its own, such as a review by the service owner. {DeployWindow(feedback)}",
                where
            )
            : Finding.Manual(
                "process.removeReceiptWait",
                $"Remove the feedback task '{feedback}' after the {sender} service task '{service.Id}'. In v8 it held the instance until the receipt arrived. In v9 the service task waits for the receipt itself, and nothing moves an instance on from the feedback task, so instances would wait there for good. That includes instances already waiting in it when the first v9 version is deployed, so deploy that version at a quiet time, when none is waiting. {WaitingInstances(feedback)} Keep the task only if it is a step of its own, such as a review by the service owner, that your system ends with process/next.",
                where
            );
    }

    private static string DeployWindow(string feedback) =>
        $"Deploy the first v9 version at a quiet time, when no instance is waiting in the feedback task '{feedback}' for an eFormidling or Fiks Arkiv receipt: v9 does not move such an instance on when its receipt arrives. {WaitingInstances(feedback)}";

    private static string WaitingInstances(string feedback) =>
        $"To see which are waiting, search the app's instances in Storage with process.currentTask={feedback}.";
}
