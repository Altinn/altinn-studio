using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the feedback task a v8 app put after a Fiks Arkiv task to wait for the receipt, which in v9 would hold every
/// instance for good: the v9 Fiks Arkiv task waits for the receipt itself and ends with its error action, by default
/// <c>reject</c>, when the archiving fails.
/// </summary>
/// <remarks>
/// The shape removed is the one Altinn Studio's Fiks Arkiv template made: the Fiks Arkiv task, optionally a gateway with
/// a <c>reject</c> branch and one other, the feedback task on the other branch, and after it either the next element or
/// a second such gateway. The second gateway goes too, when its <c>reject</c> branch leads where the first one's does,
/// so a failed receipt still ends up there. Any other shape, or a feedback task that something else in the app names, is
/// left for <see cref="FeedbackTasksBehindServiceTasks"/> to report. So is one between gateways when the error action is
/// not <c>reject</c>, or may not be: the gateways route on <c>reject</c>, and a failed archiving would take their other
/// branch.
/// </remarks>
internal sealed class FiksArkivFeedbackTasks : IMigration
{
    private const string Reject = "reject";

    public string Id => "app.fiksArkivFeedbackTasks";
    public string Name => "Feedback tasks after Fiks Arkiv";
    public string CleanMessage => "No feedback task to remove after a Fiks Arkiv task";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Edits(FormsAppFiles.Process);
        var code = migration.ReadsSource(V8Code.Files);
        var settings = migration.ReadsSource(FormsAppFiles.AppSettings);
        var metadata = migration.Reads(FormsAppFiles.Metadata);
        var policy = migration.Reads(FormsAppFiles.Policy);
        var uiFolders = migration.Reads(FormsAppFiles.UiFolderFiles);
        var json = migration.Reads(FormsAppFiles.AppJsonFiles);
        migration.Runs(run =>
        {
            if (run.Open(process) is not { } file)
                return;

            var rewiring = new ProcessRewiring(file.Document);
            bool IsNamed(string id) =>
                run.Read(uiFolders)
                    .Any(ui => ui.Path.Value.StartsWith($"{AppPaths.Ui}/{id}/", StringComparison.OrdinalIgnoreCase))
                || run.Read(metadata) is { } application && NamedInMetadata(application.Document, id)
                || run.Read(policy) is { } rules && NamedInPolicy(rules.Document, id)
                || run.Read(json)
                    .Any(source =>
                        TextContent.TryDecode(source.Bytes.Span, out var text)
                        && text.Value.Contains($"\"{id}\"", StringComparison.Ordinal)
                    )
                || run.Read(code)
                    .Any(source =>
                        source
                            .Root.DescendantTokens()
                            .Any(token => token.IsKind(SyntaxKind.StringLiteralToken) && token.ValueText == id)
                    );

            var removed = false;
            foreach (var fiksArkiv in rewiring.Tasks.Where(IsFiksArkiv).ToList())
            {
                if (Find(rewiring, fiksArkiv.Value.Id) is not { } found || IsNamed(found.Feedback.Value.Id))
                    continue;

                if (
                    found.Into.Value.Source != fiksArkiv.Value.Id
                    && OtherErrorAction(FiksArkivSection.Of(run.Read(code)), run.Read(settings)) is var (why, where)
                )
                {
                    run.Report(
                        Finding.Manual(
                            "process.receiptWaitWithOtherAction",
                            $"Left the feedback task '{found.Feedback.Value.Id}' after the Fiks Arkiv service task '{fiksArkiv.Value.Id}' in {file.Path}: {why}, and the gateways around the feedback task route on '{Reject}'. In v9 the Fiks Arkiv task ends with its error action when the archiving fails. Route that action where a failed archiving should go, and remove the feedback task.",
                            [.. Where(file.Path, found.Feedback, fiksArkiv), where]
                        )
                    );
                    continue;
                }

                if (!rewiring.TryTakeOut(found.Into, found.Continuation, [.. found.Removed]))
                    continue;
                removed = true;
                run.Report(
                    Finding.Warning(
                        "process.removedReceiptWait",
                        $"Removed the feedback task '{found.Feedback.Value.Id}'{(found.SecondGateway is { } second ? $", and the gateway '{second}' after it," : "")} after the Fiks Arkiv service task '{fiksArkiv.Value.Id}' in {file.Path}. '{found.Into.Value.Source}' now leads straight to '{rewiring.Target(found.Into)}'. In v8 the feedback task held the instance until the receipt arrived. In v9 the Fiks Arkiv task waits for the receipt itself and ends with its error action when the archiving fails, and nothing would move an instance on from the feedback task. Deploy the first v9 version at a quiet time, when no instance is waiting in the feedback task: v9 cannot move those on. {FeedbackTasksBehindServiceTasks.WaitingInstances(found.Feedback.Value.Id)}",
                        Where(file.Path, found.Feedback, fiksArkiv)
                    )
                );
            }

            if (removed)
                rewiring.Write(new V9ProcessWriter(file.Edit));
        });
    }

    private static bool IsFiksArkiv(V9ProcessGraph.Task task) =>
        task.Value is { Element: ProcessTaskElement.ServiceTask, TaskType: "fiksArkiv" };

    /// <param name="Into">The flow to the feedback task, from the Fiks Arkiv task or the gateway after it.</param>
    /// <param name="Feedback">The feedback task.</param>
    /// <param name="Continuation">The flow whose target <paramref name="Into"/> is to lead to.</param>
    /// <param name="Removed">The elements to remove, the feedback task among them.</param>
    /// <param name="SecondGateway">The gateway after the feedback task, when it is one of them.</param>
    private sealed record Found(
        V9ProcessGraph.Flow Into,
        V9ProcessGraph.Task Feedback,
        V9ProcessGraph.Flow Continuation,
        ValueList<string?> Removed,
        string? SecondGateway = null
    );

    private static Found? Find(ProcessRewiring process, string fiksArkiv)
    {
        if (process.Outgoing(fiksArkiv) is not [var into])
            return null;

        V9ProcessGraph.Flow? reject = null;
        var next = process.Target(into);
        if (process.ExclusiveGateway(next) is not null)
        {
            if (process.Incoming(next).Count != 1 || Branches(process, next) is not var (first, other))
                return null;
            (reject, into) = (first, other);
            next = process.Target(into);
        }

        if (
            process.Task(next) is not { Value: { Element: ProcessTaskElement.Task, TaskType: "feedback" } } feedback
            || process.Incoming(next).Count != 1
            || process.Outgoing(next) is not [var leaving]
        )
            return null;

        var alone = new Found(into, feedback, leaving, [next, leaving.Value.Id]);
        var after = process.Target(leaving);
        if (!process.IsGateway(after))
            return alone;
        if (
            reject is null
            || Branches(process, after) is not var (secondReject, secondOther)
            || process.Target(secondReject) != process.Target(reject)
        )
            return null;

        // Another branch leads to the second gateway too, so it stays, and the first gateway leads to it. v9 passes the
        // Fiks Arkiv task's action on through both, and the first one has already taken a 'reject'.
        if (process.Incoming(after).Count != 1)
            return alone;
        return process.IsGateway(process.Target(secondOther))
            ? null
            : new Found(
                into,
                feedback,
                secondOther,
                [next, leaving.Value.Id, after, secondReject.Value.Id, secondOther.Value.Id],
                after
            );
    }

    // The reject branch and the other branch of a gateway that has one that takes 'reject' and one taken otherwise.
    private static (V9ProcessGraph.Flow Reject, V9ProcessGraph.Flow Other)? Branches(
        ProcessRewiring process,
        string gatewayId
    )
    {
        if (
            process.ExclusiveGateway(gatewayId) is not { Value: var gateway }
            || process.Outgoing(gatewayId) is not [var first, var second]
        )
            return null;

        var (reject, other) =
            GatewayConditions.Test(gateway, first.Value) == GatewayTest.Reject ? (first, second) : (second, first);
        return
            GatewayConditions.Test(gateway, reject.Value) == GatewayTest.Reject
            && GatewayConditions.Test(gateway, other.Value) is GatewayTest.NotReject or GatewayTest.Otherwise
            ? (reject, other)
            : null;
    }

    // Why the Fiks Arkiv task may end with another action than 'reject' when the archiving fails, and where it says so.
    private static (string Why, Evidence Where)? OtherErrorAction(
        FiksArkivSection section,
        ValueList<ReadFile<AppSettingsDocument>> files
    )
    {
        if (section.ConfiguredAt is { } configured)
            return (
                $"{configured.Path} sets the Fiks Arkiv configuration in code, so its errorHandling.action may not be '{Reject}'",
                configured
            );
        if (section.Name is not { } name)
            return section.NamedAt is { } named
                ? (
                    $"{named.Path} names the section of the Fiks Arkiv settings with something the upgrade cannot read, so its errorHandling.action may not be '{Reject}'",
                    named
                )
                : null;

        var setting = V8Settings.FiksArkivErrorAction.In(name);
        foreach (var file in files)
        {
            if (
                new AppSettingsParser(file.Document).TryParse(setting, out var action, out _)
                && !string.IsNullOrWhiteSpace(action?.Value)
                && action.Value != Reject
            )
                return (
                    $"errorHandling.action in {file.Path} is '{action.Value}'",
                    new Evidence(file.Path, action.Range.Start.Line, setting.Key)
                );
        }

        return null;
    }

    private static bool NamedInMetadata(FormsApplicationMetadataDocument document, string id)
    {
        var parser = new V9ApplicationMetadataParser(document);
        return document.DataTypes.Any(entry =>
            !parser.TryParse(entry, out var dataType, out _) || dataType.TaskIds?.Contains(id) == true
        );
    }

    // A rule that cannot be read may name the task.
    private static bool NamedInPolicy(FormsPolicyDocument document, string id)
    {
        var rules = PolicyRules.Parsed(document);
        return rules.Count != document.Rules.Count
            || rules.Exists(rule =>
                rule.Rule.Resources.Any(resource => resource.Find(PolicyAttributes.Task)?.Value.Trim() == id)
            );
    }

    private static ValueList<Evidence> Where(AppPath path, V9ProcessGraph.Task feedback, V9ProcessGraph.Task service) =>
        [
            new Evidence(path, feedback.Entry.Range.Start.Line, feedback.Value.Id),
            new Evidence(path, service.Entry.Range.Start.Line, service.Value.Id),
        ];
}
