using System.Diagnostics;
using Altinn.App.Api.Infrastructure.Authentication;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.App.Api.Controllers;

/// <summary>
/// Controller for handling workflow engine callbacks. Authenticated via the WorkflowEngineCallback scheme:
/// the engine replays the app-minted JWT (bound to this instance) in the Authorization: Bearer header.
/// </summary>
[ApiController]
[Authorize(AuthenticationSchemes = WorkflowEngineCallbackDefaults.AuthenticationScheme)]
[Route("{org}/{app}/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/workflow-engine-callbacks")]
public class WorkflowEngineCallbackController : ControllerBase
{
    private const string CollectionKeyHeader = "Collection-Key";

    private readonly IServiceProvider _serviceProvider;
    private readonly WorkflowCallbackStateService _workflowCallbackStateService;
    private readonly ILogger<WorkflowEngineCallbackController> _logger;
    private readonly Telemetry? _telemetry;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkflowEngineCallbackController"/> class.
    /// </summary>
    public WorkflowEngineCallbackController(
        IServiceProvider serviceProvider,
        ILogger<WorkflowEngineCallbackController> logger,
        Telemetry? telemetry = null
    )
    {
        _serviceProvider = serviceProvider;
        _workflowCallbackStateService = serviceProvider.GetRequiredService<WorkflowCallbackStateService>();
        _logger = logger;
        _telemetry = telemetry;
    }

    /// <summary>
    /// Executes a command based on the provided command key.
    /// </summary>
    [HttpPost("{commandKey}")]
    [ProducesResponseType(typeof(AppCallbackResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ExecuteCommand(
        [FromRoute] string org,
        [FromRoute] string app,
        [FromRoute] int instanceOwnerPartyId,
        [FromRoute] Guid instanceGuid,
        [FromRoute] string commandKey,
        [FromBody] AppCallbackPayload payload,
        CancellationToken cancellationToken
    )
    {
        using Activity? activity = _telemetry?.StartProcessCallbackActivity(instanceGuid, commandKey);

        var appId = new AppIdentifier(org, app);
        var instanceId = new InstanceIdentifier(instanceOwnerPartyId, instanceGuid);

        Actor actor = WorkflowCallbackActorClaim.Read(User);

        if (payload.State is null)
        {
            _logger.LogError(
                "State blob is missing from callback payload. CommandKey: {CommandKey}, Instance: {InstanceId}.",
                commandKey,
                instanceId
            );
            activity?.SetStatus(ActivityStatusCode.Error, "Missing state blob");
            return NonRetryableProblem(
                "Missing State",
                "State blob is missing from callback payload.",
                StatusCodes.Status422UnprocessableEntity
            );
        }

        if (commandKey == ProcessingStatusAcquirer.Key)
        {
            return await AcquireProcessingStatus(
                instanceId,
                payload,
                actor,
                payload.State,
                activity,
                cancellationToken
            );
        }

        IWorkflowEngineCommand? command = _serviceProvider
            .GetServices<IWorkflowEngineCommand>()
            .FirstOrDefault(x => x.GetKey() == commandKey);

        if (command is null)
        {
            _logger.LogError(
                "Workflow app command '{CommandKey}' not found. Instance: {InstanceId}.",
                commandKey,
                instanceId
            );
            activity?.SetStatus(ActivityStatusCode.Error, "Command not found");
            return NonRetryableProblem(
                "Command Not Found",
                "Workflow app command not found.",
                StatusCodes.Status404NotFound
            );
        }

        InstanceDataUnitOfWork instanceDataUnitOfWork;
        WorkflowCallbackStateCarry stateCarry;
        try
        {
            (instanceDataUnitOfWork, stateCarry) = await _workflowCallbackStateService.RestoreState(
                instanceId,
                payload.State,
                actor.Language
            );
        }
        catch (WorkflowCallbackStateException e)
        {
            _logger.LogError(
                e,
                "Failed to restore workflow callback state. CommandKey: {CommandKey}, Instance: {InstanceId}.",
                commandKey,
                instanceId
            );
            activity?.SetStatus(ActivityStatusCode.Error, "Invalid callback state");
            return NonRetryableProblem(
                "Invalid State",
                "Workflow callback state could not be restored for this instance.",
                StatusCodes.Status422UnprocessableEntity
            );
        }

        string? currentTaskId = instanceDataUnitOfWork.Instance.Process?.CurrentTask?.ElementId;

        // A step's first attempt and its re-execution after a deferral have nothing committed under the step id, so
        // only an attempt the engine flags asks Storage.
        WorkflowAggregateSaveOutcome? committedRun = null;
        if (payload.PreviousAttemptUnsettled)
        {
            CommittedRunLookup lookup = await LookUpCommittedRun(
                instanceDataUnitOfWork,
                command,
                payload,
                instanceId,
                currentTaskId,
                activity,
                cancellationToken
            );
            if (lookup.Problem is { } lookupProblem)
            {
                return lookupProblem;
            }

            committedRun = lookup.CommittedRun;
        }

        WorkflowEngineCommandResult result;
        try
        {
            var context = new WorkflowEngineCommandContext
            {
                AppId = appId,
                InstanceId = instanceId,
                InstanceDataMutator = instanceDataUnitOfWork,
                CancellationToken = cancellationToken,
                Payload = payload,
                Actor = actor,
                StateCarry = stateCarry,
            };
            result = committedRun is null ? await command.Execute(context) : await command.FollowCommittedRun(context);
        }
        // Answered here rather than by the global conflict filter, whose 409 the engine would not retry.
        catch (Exception) when (instanceDataUnitOfWork.StaleRead is { } escapedStaleRead)
        {
            return StaleReadProblem(command.GetKey(), instanceId, currentTaskId, escapedStaleRead, activity);
        }
        // A command that lets a 403 escape, such as from app code it runs, gets the same diagnosis as one that
        // reports it. The exception still reaches the engine as a retryable 500, like any other a command throws.
        catch (Exception ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
        {
            ReportServiceOwnerDenial(command.GetKey(), instanceId, activity);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }

        if (result is DecidedWorkflowEngineCommandResult && payload.StepId == Guid.Empty)
        {
            result = StepIdMissing(command.GetKey());
        }

        // A stale read fails the step retryably whatever the handler returned, also after it caught the exception. The
        // engine flags the retry, which goes on from the save of the attempt that changed the element.
        if (instanceDataUnitOfWork.StaleRead is { } staleRead)
        {
            return StaleReadProblem(command.GetKey(), instanceId, currentTaskId, staleRead, activity);
        }

        if (committedRun is { } committed)
        {
            if (result is CommittedRunWorkflowEngineCommandResult follow)
            {
                result = Derive(follow.Derive, decided: null, committed, command.GetKey(), instanceId, currentTaskId);
            }
        }
        else if (result is DecidedWorkflowEngineCommandResult or SuccessfulWorkflowEngineCommandResult)
        {
            //TODO: Consider rewriting IInstanceDataMutator so that we can construct one that doesn't allow abandonment in this scenario. Don't think it makes sense when the workflow engine is the caller.
            if (instanceDataUnitOfWork.HasAbandonIssues)
            {
                _logger.LogError(
                    "Data abandonment detected during callback. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    commandKey,
                    instanceId,
                    currentTaskId
                );

                activity?.SetStatus(ActivityStatusCode.Error, "Data abandonment detected");

                return NonRetryableProblem(
                    "Data Abandonment",
                    "Data abandonment detected during callback.",
                    StatusCodes.Status422UnprocessableEntity
                );
            }

            var decided = result as DecidedWorkflowEngineCommandResult;
            string? callerResult = decided is null ? null : ServiceTaskVerdictFormat.Write(decided.Verdict);
            StepSave save = await Save(
                instanceDataUnitOfWork,
                command,
                payload,
                callerResult,
                instanceId,
                currentTaskId,
                activity,
                cancellationToken
            );
            if (save.Problem is { } saveProblem)
            {
                return saveProblem;
            }

            if (save.Refusal is { } refusal)
            {
                result = refusal;
            }
            else if (decided is not null && save.Outcome is { } saved)
            {
                result = Derive(decided.Derive, decided.Verdict, saved, command.GetKey(), instanceId, currentTaskId);
            }
        }

        switch (result)
        {
            case SuccessfulWorkflowEngineCommandResult success:
            {
                string updatedState = await _workflowCallbackStateService.CaptureState(
                    instanceDataUnitOfWork,
                    stateCarry
                );

                // Successors need the saved, signed state, including Storage-assigned IDs.
                if (success.ServiceTaskContinuation is { } continuation)
                {
                    await RunServiceTaskRelay(
                        continuation,
                        appId,
                        instanceId,
                        payload,
                        actor,
                        instanceDataUnitOfWork,
                        updatedState,
                        success.ProcessNextContinuation?.Action,
                        cancellationToken
                    );

                    activity?.SetStatus(ActivityStatusCode.Ok);
                    return Ok(new AppCallbackResponse { State = updatedState });
                }

                if (success.ProcessNextContinuation is { } processNextContinuation)
                {
                    if (GetCollectionKey() is not { } collectionKey)
                    {
                        return MissingCollectionKey(commandKey, instanceId, activity);
                    }

                    await _serviceProvider
                        .GetRequiredService<IProcessEngine>()
                        .EnqueueProcessNext(
                            instanceDataUnitOfWork,
                            actor,
                            payload.WorkflowId,
                            collectionKey,
                            updatedState,
                            payload.ExecutionReferenceTime,
                            processNextContinuation.Action,
                            cancellationToken: cancellationToken
                        );
                }

                activity?.SetStatus(ActivityStatusCode.Ok);
                return Ok(new AppCallbackResponse { State = updatedState });
            }

            case DeferredWorkflowEngineCommandResult deferred:
                // Deferrals echo the incoming state, so staged writes would be lost.
                DataElementChanges deferredChanges = instanceDataUnitOfWork.GetDataElementChanges(false);
                bool hasInstanceFieldChanges;
                try
                {
                    hasInstanceFieldChanges = instanceDataUnitOfWork.HasInstanceFieldChanges();
                }
                catch (InstanceChangeNotSavableException ex)
                {
                    return InstanceChangeNotSavableProblem(ex, commandKey, instanceId, currentTaskId, activity);
                }

                if (deferredChanges.AllChanges.Count > 0 || hasInstanceFieldChanges)
                {
                    _logger.LogError(
                        "Callback handler deferred after modifying instance data ({ChangeCount} change(s)). "
                            + "A deferral is stateless: move the work that records data into its own step. "
                            + "CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                        deferredChanges.AllChanges.Count,
                        command.GetKey(),
                        instanceId,
                        currentTaskId
                    );
                    activity?.SetStatus(ActivityStatusCode.Error, "Deferring handler modified instance data");
                    return NonRetryableProblem(
                        "Deferral With Data Changes",
                        "A deferring handler must not modify instance data — a deferral is stateless. "
                            + "Move the work that records data into its own pipeline step.",
                        StatusCodes.Status422UnprocessableEntity
                    );
                }

                // The resolved command's own key, so nothing route-derived reaches the log.
                _logger.LogInformation(
                    "Callback handler deferred. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}, Delay: {Delay}",
                    command.GetKey(),
                    instanceId,
                    currentTaskId,
                    deferred.Delay
                );
                activity?.SetStatus(ActivityStatusCode.Ok);

                return Ok(
                    new AppCallbackResponse
                    {
                        State = payload.State,
                        Defer = new AppCallbackDeferral { Delay = deferred.Delay, Reason = deferred.Reason },
                    }
                );

            case FailedWorkflowEngineCommandResult failed:
                // The resolved command's own key, as in the deferral branch above.
                _logger.LogError(
                    "Callback handler failed. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}, Error: {ErrorMessage}, ExceptionType: {ExceptionType}",
                    command.GetKey(),
                    instanceId,
                    currentTaskId,
                    failed.ErrorMessage,
                    failed.ExceptionType
                );

                if (failed.ServiceOwnerAuthorizationDenied)
                {
                    ReportServiceOwnerDenial(command.GetKey(), instanceId, activity);
                }

                activity?.SetStatus(ActivityStatusCode.Error, failed.ErrorMessage);

                if (failed.NonRetryable)
                {
                    return NonRetryableProblem(
                        failed.ExceptionType,
                        failed.ErrorMessage,
                        StatusCodes.Status422UnprocessableEntity
                    );
                }

                return Problem(
                    title: failed.ExceptionType,
                    detail: failed.ErrorMessage,
                    statusCode: StatusCodes.Status500InternalServerError
                );

            default:
                _logger.LogError(
                    "Unexpected callback result type: {ResultType}. CommandKey: {CommandKey}, Instance: {InstanceId}",
                    result.GetType().Name,
                    commandKey,
                    instanceId
                );
                throw new InvalidOperationException($"Unexpected result type: {result.GetType().Name}");
        }
    }

    private readonly record struct StepSave(
        IActionResult? Problem,
        WorkflowAggregateSaveOutcome? Outcome,
        FailedWorkflowEngineCommandResult? Refusal = null
    );

    /// <summary>
    /// Saves what the step staged, with <paramref name="callerResult"/>, and answers how Storage took the save, or
    /// the step's failure when Storage refused it.
    /// </summary>
    private async Task<StepSave> Save(
        InstanceDataUnitOfWork instanceDataUnitOfWork,
        IWorkflowEngineCommand command,
        AppCallbackPayload payload,
        string? callerResult,
        InstanceIdentifier instanceId,
        string? currentTaskId,
        Activity? activity,
        CancellationToken cancellationToken
    )
    {
        string commandKey = command.GetKey();
        try
        {
            DataElementChanges changes = instanceDataUnitOfWork.GetDataElementChanges(false);
            // StepId is stable across retries and prevents duplicate Storage mutations.
            WorkflowAggregateSaveOutcome outcome = await instanceDataUnitOfWork.SaveWorkflowOwnedAggregate(
                changes,
                payload.StepId.ToString(),
                callerResult,
                cancellationToken
            );
            if (outcome.Kind == WorkflowAggregateSaveKind.NothingToSave)
            {
                _logger.LogDebug(
                    "Workflow callback had no Storage mutation to save. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    commandKey,
                    instanceId,
                    currentTaskId
                );
            }
            else if (outcome.Kind == WorkflowAggregateSaveKind.Replayed)
            {
                _logger.LogInformation(
                    "Storage replayed workflow callback mutation. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    commandKey,
                    instanceId,
                    currentTaskId
                );
            }

            return new StepSave(Problem: null, outcome);
        }
        catch (InstanceChangeNotSavableException ex)
        {
            return new StepSave(
                InstanceChangeNotSavableProblem(ex, commandKey, instanceId, currentTaskId, activity),
                Outcome: null
            );
        }
        catch (InstanceDataStaleException ex)
        {
            _logger.LogError(
                ex,
                "Storage rejected workflow callback save with 412 Precondition Failed. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                commandKey,
                instanceId,
                currentTaskId
            );
            activity?.SetStatus(ActivityStatusCode.Error, "Stale callback state");
            return new StepSave(
                NonRetryableProblem(
                    "StoragePreconditionFailedException",
                    "Storage rejected workflow callback save with 412 Precondition Failed. The workflow callback state is stale.",
                    StatusCodes.Status422UnprocessableEntity
                ),
                Outcome: null
            );
        }
        catch (InstanceMutationCallerResultForbiddenException ex)
        {
            _logger.LogError(
                ex,
                "Storage refused a workflow callback save that went out with an overridden authentication method. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                commandKey,
                instanceId,
                currentTaskId
            );
            activity?.SetStatus(ActivityStatusCode.Error, "Step result sent with an overridden authentication method");
            return new StepSave(
                NonRetryableProblem(
                    nameof(InstanceMutationCallerResultForbiddenException),
                    ex.Message,
                    StatusCodes.Status422UnprocessableEntity
                ),
                Outcome: null
            );
        }
        // A Storage that does not keep a callerResult refuses a save of the result alone, and a retry would only run
        // the handler again.
        catch (PlatformHttpException ex)
            when (callerResult is not null && ex.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            return new StepSave(
                Problem: null,
                Outcome: null,
                StorageKeepsNoResult(
                    $"Storage refused the save of this {commandKey} step, which carried the step's result, with 400 "
                        + $"Bad Request: {ex.Message}"
                )
            );
        }
        catch (PlatformHttpException ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
        {
            return new StepSave(
                StorageForbidden(
                    ex,
                    "Storage rejected workflow callback save with 403 Forbidden.",
                    commandKey,
                    instanceId,
                    currentTaskId,
                    activity
                ),
                Outcome: null
            );
        }
    }

    private readonly record struct CommittedRunLookup(
        IActionResult? Problem,
        WorkflowAggregateSaveOutcome? CommittedRun
    );

    /// <summary>
    /// Asks Storage whether an earlier run of the step committed a save this run can go on from, with the save's key
    /// and preconditions. A committed save comes back rebuilt from Storage.
    /// </summary>
    private async Task<CommittedRunLookup> LookUpCommittedRun(
        InstanceDataUnitOfWork instanceDataUnitOfWork,
        IWorkflowEngineCommand command,
        AppCallbackPayload payload,
        InstanceIdentifier instanceId,
        string? currentTaskId,
        Activity? activity,
        CancellationToken cancellationToken
    )
    {
        string commandKey = command.GetKey();
        try
        {
            WorkflowAggregateSaveOutcome? committed =
                await instanceDataUnitOfWork.LookUpCommittedWorkflowOwnedAggregate(
                    payload.StepId.ToString(),
                    cancellationToken
                );
            if (committed is not null)
            {
                _logger.LogInformation(
                    "An earlier run of this step committed its save, so the step goes on from that run without running its handler. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    commandKey,
                    instanceId,
                    currentTaskId
                );
            }

            return new CommittedRunLookup(Problem: null, committed);
        }
        catch (PlatformHttpException ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
        {
            return new CommittedRunLookup(
                StorageForbidden(
                    ex,
                    "Storage rejected the lookup of the workflow callback's save with 403 Forbidden.",
                    commandKey,
                    instanceId,
                    currentTaskId,
                    activity
                ),
                CommittedRun: null
            );
        }
    }

    private ObjectResult StorageForbidden(
        PlatformHttpException exception,
        string rejection,
        string commandKey,
        InstanceIdentifier instanceId,
        string? currentTaskId,
        Activity? activity
    )
    {
        _logger.LogError(
            exception,
            rejection + " CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
            commandKey,
            instanceId,
            currentTaskId
        );
        ReportServiceOwnerDenial(commandKey, instanceId, activity);
        activity?.SetStatus(ActivityStatusCode.Error, rejection);

        // Retryable, like a 403 inside a command. Storage also answers 403 when Altinn Authorization
        // fails to reach a decision, and its response does not distinguish that from a missing grant, so
        // a permanent failure would fail every in-flight step during an Authorization outage. Storage
        // authorizes before it commits anything, so the same step saves once the cause is gone. The
        // answer is a 500 and not Storage's 403 because the engine's default retry strategy stops on
        // a 403.
        return Problem(
            title: exception.GetType().Name,
            detail: rejection,
            statusCode: StatusCodes.Status500InternalServerError
        );
    }

    /// <summary>
    /// Goes on from the verdict Storage committed, which on a replay is another run's. <paramref name="decided"/> is
    /// this run's own verdict, null when its handler did not run.
    /// </summary>
    private WorkflowEngineCommandResult Derive(
        Func<ServiceTaskVerdict, WorkflowEngineCommandResult> derive,
        ServiceTaskVerdict? decided,
        WorkflowAggregateSaveOutcome saved,
        string commandKey,
        InstanceIdentifier instanceId,
        string? currentTaskId
    )
    {
        if (ServiceTaskVerdictFormat.Read(saved.CallerResult) is not { } committed)
        {
            return CommittedVerdictFailure(commandKey, saved);
        }

        if (decided is not null && saved.Kind == WorkflowAggregateSaveKind.Replayed && committed != decided)
        {
            _logger.LogInformation(
                "A run of this step decided {OwnResult}, and goes on from {CommittedResult}, which another run committed first. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                ServiceTaskVerdictFormat.Write(decided),
                saved.CallerResult,
                commandKey,
                instanceId,
                currentTaskId
            );
        }

        return derive(committed);
    }

    private ObjectResult StaleReadProblem(
        string commandKey,
        InstanceIdentifier instanceId,
        string? currentTaskId,
        DataElementIdentifier staleRead,
        Activity? activity
    )
    {
        _logger.LogWarning(
            "Callback read data element {DataElementId}, which was replaced after the callback state was captured, so the step is retried. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
            staleRead.Id,
            commandKey,
            instanceId,
            currentTaskId
        );
        activity?.SetStatus(ActivityStatusCode.Error, "Stale read");
        return Problem(
            title: "Stale Read",
            detail: $"Data element {staleRead.Id} was replaced after the callback state was captured.",
            statusCode: StatusCodes.Status500InternalServerError
        );
    }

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

    private const string CommittedResultMissingCode = "ServiceTaskCommittedResultMissing";

    private static FailedWorkflowEngineCommandResult StorageKeepsNoResult(string answer) =>
        FailedWorkflowEngineCommandResult.Permanent(
            answer + " A Storage that does not keep a mutation's callerResult answers so, and must be upgraded first.",
            CommittedResultMissingCode
        );

    private static FailedWorkflowEngineCommandResult StepIdMissing(string commandKey) =>
        FailedWorkflowEngineCommandResult.Permanent(
            $"The workflow engine supplied no step id for this {commandKey} step. The step's save, its result and "
                + "the workflows it enqueues are keyed on the step id, and an empty one would be shared by every "
                + "step. Upgrade the workflow engine to a version that sends stepId.",
            "StepIdMissing"
        );

    // A service-owner 403 reads as a platform failure but is usually a policy gap. It is logged and tagged separately so
    // ops can tell a policy change from a redrive. The app's own metadata names the app, because route values are
    // caller-supplied.
    private void ReportServiceOwnerDenial(string commandKey, InstanceIdentifier instanceId, Activity? activity)
    {
        activity?.SetTag(Telemetry.InternalLabels.ServiceOwnerAuthorizationDenied, true);

        ApplicationMetadata appMetadata = _serviceProvider.GetRequiredService<IAppMetadata>().ApplicationMetadata;

        _logger.LogError(
            "{ServiceOwnerAuthorizationDiagnosis} CommandKey: {CommandKey}, Instance: {InstanceId}.",
            ServiceOwnerAuthorizationDiagnostics.Describe(appMetadata),
            commandKey,
            instanceId
        );
    }

    private async Task<IActionResult> AcquireProcessingStatus(
        InstanceIdentifier instanceId,
        AppCallbackPayload payload,
        Actor actor,
        string state,
        Activity? activity,
        CancellationToken cancellationToken
    )
    {
        // A payload means process/next, whose continuation needs the collection key; refuse before claiming.
        string? collectionKey = GetCollectionKey();
        if (payload.Payload is not null && collectionKey is null)
        {
            return MissingCollectionKey(ProcessingStatusAcquirer.Key, instanceId, activity);
        }

        ProcessingStatusAcquisition acquisition;
        try
        {
            acquisition = await _serviceProvider
                .GetRequiredService<ProcessingStatusAcquirer>()
                .Acquire(instanceId, payload, actor, state, collectionKey, cancellationToken);
        }
        catch (WorkflowCallbackStateException e)
        {
            _logger.LogError(
                e,
                "Failed to restore workflow callback state. CommandKey: {CommandKey}, Instance: {InstanceId}.",
                ProcessingStatusAcquirer.Key,
                instanceId
            );
            activity?.SetStatus(ActivityStatusCode.Error, "Invalid callback state");
            return NonRetryableProblem(
                "Invalid State",
                "Workflow callback state could not be restored for this instance.",
                StatusCodes.Status422UnprocessableEntity
            );
        }
        // The acquire also saves to Storage as the service owner, so a 403 on it gets the same diagnosis before it
        // reaches the engine as a retryable 500.
        catch (Exception e) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(e))
        {
            ReportServiceOwnerDenial(ProcessingStatusAcquirer.Key, instanceId, activity);
            activity?.SetStatus(ActivityStatusCode.Error, e.Message);
            throw;
        }

        switch (acquisition)
        {
            case ProcessingStatusAcquisition.Acquired acquired:
                activity?.SetStatus(ActivityStatusCode.Ok);
                return Ok(new AppCallbackResponse { State = acquired.State });

            case ProcessingStatusAcquisition.Superseded superseded:
                _logger.LogInformation(
                    "Process/next acquire lost to a newer change and completes without a transition. Instance: {InstanceId}, Storage status: {StatusCode}.",
                    instanceId,
                    (int)superseded.Exception.Response.StatusCode
                );
                activity?.SetStatus(ActivityStatusCode.Ok);
                return Ok(new AppCallbackResponse { State = state });

            case ProcessingStatusAcquisition.Rejected rejected:
                _logger.LogError(
                    "Callback handler failed. CommandKey: {CommandKey}, Instance: {InstanceId}, Error: {ErrorMessage}, ExceptionType: {ExceptionType}",
                    ProcessingStatusAcquirer.Key,
                    instanceId,
                    rejected.Message,
                    rejected.ExceptionType
                );
                activity?.SetStatus(ActivityStatusCode.Error, rejected.Message);
                return NonRetryableProblem(
                    rejected.ExceptionType,
                    rejected.Message,
                    StatusCodes.Status422UnprocessableEntity
                );

            default:
                throw new UnreachableException($"Unknown acquisition outcome: {acquisition.GetType().Name}");
        }
    }

    private string? GetCollectionKey()
    {
        string collectionKey = Request.Headers[CollectionKeyHeader].ToString();
        return string.IsNullOrWhiteSpace(collectionKey) ? null : collectionKey;
    }

    private ObjectResult MissingCollectionKey(string commandKey, InstanceIdentifier instanceId, Activity? activity)
    {
        _logger.LogError(
            "Workflow callback is missing the '{Header}' header required for process-next continuation. CommandKey: {CommandKey}, Instance: {InstanceId}.",
            CollectionKeyHeader,
            commandKey,
            instanceId
        );
        activity?.SetStatus(ActivityStatusCode.Error, "Missing Collection-Key header");
        return NonRetryableProblem(
            "Missing Collection-Key",
            "Workflow callback is missing the Collection-Key header required for process-next continuation.",
            StatusCodes.Status422UnprocessableEntity
        );
    }

    private Task RunServiceTaskRelay(
        ServiceTaskContinuation continuation,
        AppIdentifier appId,
        InstanceIdentifier instanceId,
        AppCallbackPayload payload,
        Actor actor,
        InstanceDataUnitOfWork unitOfWork,
        string state,
        string? autoAdvanceAction,
        CancellationToken cancellationToken
    )
    {
        var relay = _serviceProvider.GetRequiredService<ServiceTaskRelay>();
        return relay.Continue(
            continuation,
            new ServiceTaskRelayRequest
            {
                AppId = appId,
                InstanceId = instanceId,
                Payload = payload,
                Actor = actor,
                DataAccessor = unitOfWork,
                State = state,
                AutoAdvanceAction = autoAdvanceAction,
            },
            cancellationToken
        );
    }

    // A retry runs the same code and makes the same change, so the failure is reported as non-retryable.
    private ObjectResult InstanceChangeNotSavableProblem(
        InstanceChangeNotSavableException exception,
        string commandKey,
        InstanceIdentifier instanceId,
        string? taskId,
        Activity? activity
    )
    {
        _logger.LogError(
            exception,
            "Callback handler changed the instance in a way that cannot be saved. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
            commandKey,
            instanceId,
            taskId
        );
        activity?.SetStatus(ActivityStatusCode.Error, "Instance change cannot be saved");
        return NonRetryableProblem(
            "Instance Change Not Savable",
            exception.Message,
            StatusCodes.Status422UnprocessableEntity
        );
    }

    private static ObjectResult NonRetryableProblem(string title, string detail, int statusCode)
    {
        var problemDetails = new ProblemDetails
        {
            Title = title,
            Detail = detail,
            Status = statusCode,
        };
        problemDetails.Extensions["nonRetryable"] = true;
        return new ObjectResult(problemDetails) { StatusCode = statusCode };
    }
}
