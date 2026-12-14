using System.Diagnostics;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.AltinnEvents;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.WorkflowEngine;

internal sealed class WorkflowStepCommit(ILogger logger)
{
    private const string CommittedResultMissingCode = "ServiceTaskCommittedResultMissing";

    private const string LookupRejection =
        "Storage rejected the lookup of the workflow callback's save with 403 Forbidden.";

    private const string SaveRejection = "Storage rejected workflow callback save with 403 Forbidden.";

    internal async Task<StepOutcome> Run(StepRun run)
    {
        if (run.ShouldLookUpSave && await TryFollow(run) is { } previous)
            return previous;

        WorkflowEngineCommandResult result;
        try
        {
            result = await run.Command.Execute(run.CommandContext());
        }
        catch (Exception ex) when (run.UnitOfWork.ReadFailure is { } escapedReadFailure)
        {
            return await TryFollow(run, escaped: ex) ?? new StepOutcome.UnresolvedRead(escapedReadFailure);
        }

        // A handler can catch the read error and return any result.
        if (run.UnitOfWork.ReadFailure is { } readFailure)
            return await TryFollow(run, result) ?? new StepOutcome.UnresolvedRead(readFailure);

        if (result is not (DecidedWorkflowEngineCommandResult or SuccessfulWorkflowEngineCommandResult))
            return new StepOutcome.Done(result);

        if (run.UnitOfWork.HasAbandonIssues)
            return new StepOutcome.DataAbandoned();

        return await Save(run, result);
    }

    private async Task<StepOutcome?> TryFollow(
        StepRun run,
        WorkflowEngineCommandResult? executed = null,
        Exception? escaped = null
    )
    {
        var settlement = ReadFailureOutcome.LookupFailed;
        WorkflowAggregateSaveOutcome? committed;
        try
        {
            committed = await run.UnitOfWork.LookUpCommittedWorkflowOwnedAggregate(
                run.Payload.StepId.ToString(),
                run.CancellationToken
            );
            settlement = committed is null
                ? ReadFailureOutcome.NoMatchingSave
                : ReadFailureOutcome.FollowsCommittedSave;
        }
        catch (PlatformHttpException ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
        {
            return new StepOutcome.StorageForbidden(LookupRejection);
        }
        finally
        {
            if (run.UnitOfWork.ReadFailure is { } readFailure)
            {
                var handlerFailure = escaped ?? (executed as FailedWorkflowEngineCommandResult)?.Exception;
                LogReadFailureSettled(settlement, readFailure, handlerFailure, run);
            }
        }

        if (committed is null)
            return null;

        logger.LogInformation(
            "Using the save committed by an earlier attempt. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
            run.CommandKey,
            run.InstanceId,
            run.TaskId
        );

        if (executed is DecidedWorkflowEngineCommandResult decided)
            return Derive(decided.Derive, decided.Verdict, committed, run);

        var result = await run.Command.FollowCommittedRun(run.CommandContext());
        return result is CommittedRunWorkflowEngineCommandResult follow
            ? Derive(follow.Derive, decided: null, committed, run)
            : new StepOutcome.Done(result);
    }

    private async Task<StepOutcome> Save(StepRun run, WorkflowEngineCommandResult result)
    {
        var decided = result as DecidedWorkflowEngineCommandResult;
        string? callerResult = decided is null ? null : ServiceTaskVerdictFormat.Write(decided.Verdict);
        if (callerResult?.Length > ServiceTaskVerdictFormat.MaxLength)
            return new StepOutcome.ServiceTaskResultTooLong();

        WorkflowAggregateSaveOutcome outcome;
        try
        {
            var changes = run.UnitOfWork.GetDataElementChanges(false);
            outcome = await run.UnitOfWork.SaveWorkflowOwnedAggregate(
                changes,
                run.Payload.StepId.ToString(),
                callerResult,
                run.CancellationToken
            );
            if (outcome.Kind == WorkflowAggregateSaveKind.NothingToSave)
            {
                logger.LogDebug(
                    "Workflow callback had no Storage mutation to save. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
            }
            else if (outcome.Kind == WorkflowAggregateSaveKind.Replayed)
            {
                logger.LogInformation(
                    "Storage replayed workflow callback mutation. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
            }
        }
        catch (InstanceChangeNotSavableException ex)
        {
            return new StepOutcome.ChangeNotSavable(ex);
        }
        catch (InstanceDataStaleException ex)
        {
            return new StepOutcome.StaleSave(ex);
        }
        catch (InstanceMutationCallerResultForbiddenException ex)
        {
            return new StepOutcome.CallerResultForbidden(ex);
        }
        catch (PlatformHttpException ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
        {
            return new StepOutcome.StorageForbidden(SaveRejection);
        }

        return decided is null ? new StepOutcome.Done(result) : Derive(decided.Derive, decided.Verdict, outcome, run);
    }

    private StepOutcome.Done Derive(
        Func<ServiceTaskVerdict, WorkflowEngineCommandResult> derive,
        ServiceTaskVerdict? decided,
        WorkflowAggregateSaveOutcome saved,
        StepRun run
    )
    {
        if (ServiceTaskVerdictFormat.Read(saved.CallerResult) is not { } committed)
        {
            return new StepOutcome.Done(CommittedVerdictFailure(run.CommandKey, saved));
        }

        if (decided is not null && saved.Kind == WorkflowAggregateSaveKind.Replayed && committed != decided)
        {
            logger.LogInformation(
                "Following committed verdict {CommittedKind} instead of {OwnKind}. Actions differ: {ActionsDiffer}. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                ServiceTaskVerdictFormat.KindOf(committed),
                ServiceTaskVerdictFormat.KindOf(decided),
                (committed as ServiceTaskVerdict.EndTask)?.Action != (decided as ServiceTaskVerdict.EndTask)?.Action,
                run.CommandKey,
                run.InstanceId,
                run.TaskId
            );
        }

        var result = derive(committed);
        if (
            result is SuccessfulWorkflowEngineCommandResult
            {
                ServiceTaskContinuation: ServiceTaskContinuation.CloseAndContinue
                    or ServiceTaskContinuation.CloseAndEndTask
            }
        )
        {
            run.Carry.RecordMailboxClosed();
        }
        return new StepOutcome.Done(result);
    }

    private enum ReadFailureOutcome
    {
        FollowsCommittedSave,
        NoMatchingSave,
        LookupFailed,
    }

    private void LogReadFailureSettled(
        ReadFailureOutcome outcome,
        DataElementReadFailure readFailure,
        Exception? handlerFailure,
        StepRun run
    ) =>
        logger.Log(
            outcome == ReadFailureOutcome.NoMatchingSave ? LogLevel.Error : LogLevel.Warning,
            "Storage returned {ReadStatus} for data element {DataElementId}. Outcome: {ReadFailureOutcome}. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}. Handler exception: {HandlerExceptionType} {HandlerStackTrace}",
            readFailure.StatusCode,
            readFailure.Element.Id,
            outcome,
            run.CommandKey,
            run.InstanceId,
            run.TaskId,
            handlerFailure?.GetType().Name,
            handlerFailure is null ? null : new StackTrace(handlerFailure, fNeedFileInfo: false).ToString()
        );

    private static FailedWorkflowEngineCommandResult CommittedVerdictFailure(
        string commandKey,
        WorkflowAggregateSaveOutcome saved
    ) =>
        saved switch
        {
            { Kind: WorkflowAggregateSaveKind.Saved, CallerResult: null } => StorageKeepsNoResult(
                $"Storage committed the save of this {commandKey} step without the step's result."
            ),
            { Kind: WorkflowAggregateSaveKind.Replayed, CallerResult: null } =>
                FailedWorkflowEngineCommandResult.Permanent(
                    $"Storage answered the save of this {commandKey} step without a result, so the step cannot tell "
                        + "how the run that committed the save went on. Either an earlier version of the app committed "
                        + "the save without one, and the step can be resumed on that version, or Storage does not keep "
                        + "a mutation's callerResult and must be upgraded first.",
                    CommittedResultMissingCode
                ),
            { Kind: WorkflowAggregateSaveKind.NothingToSave } => throw new UnreachableException(
                "A save that carries the step's result always reaches Storage."
            ),
            // Retryable: a newer version of the app wrote it, and a retry can reach a pod of that version.
            _ => FailedWorkflowEngineCommandResult.Retryable(
                $"Storage answered the save of this {commandKey} step with a result of "
                    + $"{saved.CallerResult?.Length ?? 0} characters that this version of the app cannot read.",
                "ServiceTaskCommittedResultUnreadable"
            ),
        };

    private static FailedWorkflowEngineCommandResult StorageKeepsNoResult(string answer) =>
        FailedWorkflowEngineCommandResult.Permanent(
            answer + " A Storage that does not keep a mutation's callerResult answers so, and must be upgraded first.",
            CommittedResultMissingCode
        );
}

internal sealed record StepRun(
    IWorkflowEngineCommand Command,
    AppIdentifier AppId,
    InstanceIdentifier InstanceId,
    InstanceDataUnitOfWork UnitOfWork,
    WorkflowCallbackStateCarry Carry,
    AppCallbackPayload Payload,
    Actor Actor,
    CancellationToken CancellationToken
)
{
    internal string CommandKey { get; } = Command.GetKey();

    // Events and notifications can be enqueued or retried after Storage has deleted the instance.
    internal bool ShouldLookUpSave =>
        Payload.EarlierAttemptUnsettled
        && Command
            is not (
                EnqueueAuxiliaryWorkflows
                or InstanceCreatedAltinnEvent
                or MovedToAltinnEvent
                or CompletedAltinnEvent
                or NotifyInstanceOwnerOnInstantiation
            );

    // A replay can replace the instance and its current task.
    internal string? TaskId { get; } = UnitOfWork.Instance.Process?.CurrentTask?.ElementId;

    internal WorkflowEngineCommandContext CommandContext() =>
        new()
        {
            AppId = AppId,
            InstanceId = InstanceId,
            InstanceDataMutator = UnitOfWork,
            CancellationToken = CancellationToken,
            Payload = Payload,
            Actor = Actor,
            StateCarry = Carry,
        };
}

internal abstract record StepOutcome
{
    private StepOutcome() { }

    internal sealed record Done(WorkflowEngineCommandResult Result) : StepOutcome;

    internal sealed record UnresolvedRead(DataElementReadFailure Failure) : StepOutcome;

    internal sealed record ServiceTaskResultTooLong : StepOutcome;

    internal sealed record DataAbandoned : StepOutcome;

    internal sealed record ChangeNotSavable(InstanceChangeNotSavableException Exception) : StepOutcome;

    internal sealed record StaleSave(InstanceDataStaleException Exception) : StepOutcome;

    internal sealed record CallerResultForbidden(InstanceMutationCallerResultForbiddenException Exception)
        : StepOutcome;

    internal sealed record StorageForbidden(string Rejection) : StepOutcome;
}
