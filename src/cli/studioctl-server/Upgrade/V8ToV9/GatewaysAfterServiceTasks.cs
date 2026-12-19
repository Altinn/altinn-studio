using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes an exclusive gateway that routes on <c>["gatewayAction"]</c> right after a pdf, subformPdf or eFormidling
/// service task, which v9 does not build with (ALTINNAPP1030).
/// </summary>
/// <remarks>
/// In v8 such a gateway saw <c>reject</c> only when a user rejected out of a failed service task. In v9 those tasks end
/// with no action and a failed service task can only be retried, so the <c>reject</c> branch is never taken and the
/// other one always is. A gateway with just those two branches is removed, and the service task leads straight to where
/// the other branch went. Any other gateway is left to a person, who knows which branch the task belongs on. So is a
/// gateway after a task the upgrade inserted, on this run or an earlier one: it was written for the user task before
/// it, where its <c>reject</c> branch is the user's choice.
/// </remarks>
internal sealed class GatewaysAfterServiceTasks : IMigration
{
    private const string Pdf = "pdf";
    private const string EFormidling = "eFormidling";

    private static readonly HashSet<string> _typesWithoutAction = new(StringComparer.Ordinal)
    {
        Pdf,
        "subformPdf",
        EFormidling,
    };

    public string Id => "app.gatewaysAfterServiceTasks";
    public string Name => "Gateways after service tasks";
    public string CleanMessage => "No gateway routes on gatewayAction after a pdf, subformPdf or eFormidling task";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Edits(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Open(process) is not { } file)
                return;

            var rewiring = new ProcessRewiring(file.Document);
            var removals = new List<Removal>();
            // Removing a gateway can put another one right after a service task, or leave another with one way in.
            while (RemoveOne(rewiring) is { } removal)
                removals.Add(removal);

            foreach (var removal in removals)
                run.Report(Removed(file.Path, rewiring, removal));
            foreach (var found in Gateways(rewiring).DistinctBy(found => found.Gateway.Value.Id))
                run.Report(Left(file.Path, rewiring, found));

            if (removals.Count > 0)
                rewiring.Write(new V9ProcessWriter(file.Edit));
        });
    }

    // A service task that ends with no action, and the gateway right after it that routes on one.
    private sealed record Found(V9ProcessGraph.Task Task, V9ProcessGraph.Flow Flow, V9ProcessGraph.Gateway Gateway);

    private sealed record Removal(Found Found, V9ProcessGraph.Flow Reject, string Next);

    private static IEnumerable<Found> Gateways(ProcessRewiring process) =>
        from task in process.Tasks
        where
            task.Value.Element == ProcessTaskElement.ServiceTask
            && task.Value.TaskType is { } type
            && _typesWithoutAction.Contains(type)
        from flow in process.Outgoing(task.Value.Id)
        let gateway = process.ExclusiveGateway(process.Target(flow))
        where
            gateway is not null
            && process
                .Outgoing(gateway.Value.Id)
                .Exists(exit =>
                    GatewayConditions.Test(gateway.Value, exit.Value)
                        is GatewayTest.Reject
                            or GatewayTest.NotReject
                            or GatewayTest.OtherAction
                )
        select new Found(task, flow, gateway);

    private static Removal? RemoveOne(ProcessRewiring process) =>
        Gateways(process).Select(found => Remove(process, found)).FirstOrDefault(removal => removal is not null);

    private static Removal? Remove(ProcessRewiring process, Found found)
    {
        var gateway = found.Gateway.Value;
        if (
            InsertedAfter(process, found.Task.Value) is not null
            || process.Incoming(gateway.Id).Count != 1
            || process.Outgoing(gateway.Id) is not [var first, var second]
        )
            return null;

        var (reject, other) =
            GatewayConditions.Test(gateway, first.Value) == GatewayTest.Reject ? (first, second) : (second, first);
        if (
            GatewayConditions.Test(gateway, reject.Value) != GatewayTest.Reject
            || GatewayConditions.Test(gateway, other.Value) is not (GatewayTest.NotReject or GatewayTest.Otherwise)
        )
            return null;

        var next = process.Target(other);
        return process.TryTakeOut(found.Flow, other, gateway.Id, other.Value.Id, reject.Value.Id)
            ? new Removal(found, reject, next)
            : null;
    }

    // The task the upgrade inserted a service task after, by the id it gives the tasks it inserts and by where it puts
    // them: right after that task, after the gateway right after it, or after another task it inserted for it. An app
    // can have a task of its own with such an id.
    private static string? InsertedAfter(ProcessRewiring process, V9ProcessTask task) =>
        process
            .Tasks.Select(other => other.Value.Id)
            .FirstOrDefault(other =>
                InsertedId(task.TaskType, other) == task.Id && Follows(process, task.Id, other, [])
            );

    private static string? InsertedId(string? type, string after) =>
        type switch
        {
            Pdf => PdfProcessPlanner.PdfTaskIdFor(after),
            EFormidling => EFormidlingServiceTasks.TaskIdFor(after),
            _ => null,
        };

    private static bool Follows(ProcessRewiring process, string id, string previous, HashSet<string> seen) =>
        seen.Add(id)
        && process
            .Incoming(id)
            .Select(flow => flow.Value.Source)
            .Any(source =>
                source == previous
                || process.ExclusiveGateway(source) is not null
                    && process.Incoming(source).Exists(flow => flow.Value.Source == previous)
                || process.Task(source) is { } between
                    && InsertedId(between.Value.TaskType, previous) == source
                    && Follows(process, source, previous, seen)
            );

    private static Finding Removed(AppPath path, ProcessRewiring process, Removal removal)
    {
        var (found, reject, next) = removal;
        var task = found.Task.Value;
        var message =
            $"Removed the exclusive gateway '{found.Gateway.Value.Id}' after the {task.TaskType} service task '{task.Id}' in {path}, and its 'reject' branch to '{reject.Value.Target}'. The service task now leads straight to '{next}'. In v8 the 'reject' branch let a user leave a failed service task. In v9 a failed service task is retried instead, and the app does not build with the gateway (ALTINNAPP1030).";
        if (process.Exists(reject.Value.Target) && process.Incoming(reject.Value.Target).Count == 0)
            message +=
                $" Nothing leads to '{reject.Value.Target}' any more. Remove it if it was only there for that branch.";
        return Finding.Warning("process.removedActionGateway", message, Where(path, found));
    }

    private static Finding Left(AppPath path, ProcessRewiring process, Found found)
    {
        var task = found.Task.Value;
        var gateway =
            $"The exclusive gateway '{found.Gateway.Value.Id}' routes on [\"gatewayAction\"] right after the {task.TaskType} service task '{task.Id}'";
        return Finding.Manual(
            "process.actionGateway",
            InsertedAfter(process, task) is { } userTask
                ? $"{gateway}, which the upgrade inserted after '{userTask}'. The gateway was written for '{userTask}', where a user chose its branch, and in v9 the service task ends with no action, so the app does not build (ALTINNAPP1030). Move the service task onto the branch that needs it, after the gateway."
                : $"{gateway}. In v9 that task ends with no action, so [\"gatewayAction\"] is always null there, and the app does not build (ALTINNAPP1030). The upgrade removes such a gateway only when it has a 'reject' branch and one other branch, and nothing else leads to it or names it. Move the service task onto the branch that needs it, or remove the gateway if it only took the user back from a failed service task.",
            Where(path, found)
        );
    }

    private static ValueList<Evidence> Where(AppPath path, Found found) =>
        [
            new Evidence(path, found.Gateway.Entry.Range.Start.Line, found.Gateway.Value.Id),
            new Evidence(path, found.Task.Entry.Range.Start.Line, found.Task.Value.Id),
        ];
}
