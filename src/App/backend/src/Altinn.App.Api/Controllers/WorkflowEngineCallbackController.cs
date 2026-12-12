using System.Diagnostics;
using System.Net;
using Altinn.App.Api.Infrastructure.Authentication;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.AltinnEvents;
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
    private const string ServiceOwnerDenied = "Service owner authorization denied";

    private readonly IServiceProvider _serviceProvider;
    private readonly WorkflowCallbackStateService _workflowCallbackStateService;
    private readonly WorkflowDataEncryptor _encryptor;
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
        _encryptor = serviceProvider.GetRequiredService<WorkflowDataEncryptor>();
        _logger = logger;
        _telemetry = telemetry;
    }

    /// <summary>
    /// Executes a command based on the provided command key.
    /// </summary>
    [HttpPost("{commandKey}")]
    [ProducesResponseType(typeof(AppCallbackResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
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

        if (payload.StepId == Guid.Empty)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Missing step ID");
            return NonRetryableProblem(
                "StepIdMissing",
                "A workflow callback requires a step ID to identify its save and successor.",
                StatusCodes.Status422UnprocessableEntity
            );
        }

        if (payload.Payload is { } commandPayload)
        {
            try
            {
                payload = payload with
                {
                    Payload = _encryptor.Unprotect(
                        commandPayload,
                        WorkflowDataKind.CommandPayload,
                        WorkflowDataEncryptor.CommandPayloadBinding(instanceGuid, commandKey)
                    ),
                };
            }
            catch (WorkflowCallbackStateException e)
            {
                _logger.LogError(
                    e,
                    "Failed to decrypt the command payload. CommandKey: {CommandKey}, Instance: {InstanceId}.",
                    commandKey,
                    instanceId
                );
                activity?.SetStatus(ActivityStatusCode.Error, "Invalid command payload");
                return NonRetryableProblem(
                    "Invalid Payload",
                    "The command payload could not be decrypted.",
                    StatusCodes.Status422UnprocessableEntity
                );
            }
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

        var run = new StepRun(
            command,
            appId,
            instanceId,
            instanceDataUnitOfWork,
            stateCarry,
            payload,
            actor,
            cancellationToken
        );
        StepOutcome outcome;
        try
        {
            outcome = await Run(run);
        }
        catch (Exception ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
        {
            ReportServiceOwnerDenial(command.GetKey(), instanceId, activity);
            activity?.SetStatus(ActivityStatusCode.Error, ServiceOwnerDenied);
            throw;
        }

        return outcome is StepOutcome.Done done
            ? await Answer(done.Result, run, activity)
            : OutcomeProblem(outcome, run, activity);
    }

    private async Task<IActionResult> Answer(WorkflowEngineCommandResult result, StepRun run, Activity? activity)
    {
        switch (result)
        {
            case SuccessfulWorkflowEngineCommandResult success:
            {
                string updatedState = await _workflowCallbackStateService.CaptureState(run.UnitOfWork, run.Carry);

                if (success.ServiceTaskContinuation is { } continuation)
                {
                    await RunServiceTaskRelay(continuation, run, updatedState, success.ProcessNextContinuation?.Action);
                    activity?.SetStatus(ActivityStatusCode.Ok);
                    return Ok(new AppCallbackResponse { State = updatedState });
                }

                if (success.ProcessNextContinuation is { } processNextContinuation)
                {
                    if (GetCollectionKey() is not { } collectionKey)
                    {
                        return MissingCollectionKey(run.CommandKey, run.InstanceId, activity);
                    }

                    await _serviceProvider
                        .GetRequiredService<IProcessEngine>()
                        .EnqueueProcessNext(
                            run.UnitOfWork,
                            run.Actor,
                            run.Payload.WorkflowId,
                            collectionKey,
                            updatedState,
                            run.Payload.ExecutionReferenceTime,
                            processNextContinuation.Action,
                            run.Payload.StepId.ToString(),
                            run.CancellationToken
                        );
                }

                activity?.SetStatus(ActivityStatusCode.Ok);
                return Ok(new AppCallbackResponse { State = updatedState });
            }

            case DeferredWorkflowEngineCommandResult deferred:
                // Deferrals echo the incoming state, so staged writes would be lost.
                DataElementChanges deferredChanges = run.UnitOfWork.GetDataElementChanges(false);
                bool hasInstanceFieldChanges;
                try
                {
                    hasInstanceFieldChanges = run.UnitOfWork.HasInstanceFieldChanges();
                }
                catch (InstanceChangeNotSavableException ex)
                {
                    return InstanceChangeNotSavableProblem(ex, run.CommandKey, run.InstanceId, run.TaskId, activity);
                }

                if (deferredChanges.AllChanges.Count > 0 || hasInstanceFieldChanges)
                {
                    _logger.LogError(
                        "Callback handler deferred after modifying instance data ({ChangeCount} change(s)). "
                            + "A deferral is stateless: move the work that records data into its own step. "
                            + "CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                        deferredChanges.AllChanges.Count,
                        run.CommandKey,
                        run.InstanceId,
                        run.TaskId
                    );
                    activity?.SetStatus(ActivityStatusCode.Error, "Deferring handler modified instance data");
                    return NonRetryableProblem(
                        "Deferral With Data Changes",
                        "A deferring handler must not modify instance data — a deferral is stateless. "
                            + "Move the work that records data into its own pipeline step.",
                        StatusCodes.Status422UnprocessableEntity
                    );
                }

                _logger.LogInformation(
                    "Callback handler deferred. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}, Delay: {Delay}",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId,
                    deferred.Delay
                );
                activity?.SetStatus(ActivityStatusCode.Ok);

                return Ok(
                    new AppCallbackResponse
                    {
                        State = run.Payload.State,
                        Defer = new AppCallbackDeferral { Delay = deferred.Delay, Reason = deferred.Reason },
                    }
                );

            case FailedWorkflowEngineCommandResult failed:
                if (failed.Exception is DataElementContentConflictException contentConflict)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, "Data element content conflict");
                    return Conflict(InstanceStateConflictResult.Create(contentConflict));
                }

                _logger.LogError(
                    "Callback handler failed. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}, Error: {ErrorMessage}, ExceptionType: {ExceptionType}",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId,
                    failed.ErrorMessage,
                    failed.ExceptionType
                );

                if (failed.ServiceOwnerAuthorizationDenied)
                {
                    ReportServiceOwnerDenial(run.CommandKey, run.InstanceId, activity);
                }

                activity?.SetStatus(ActivityStatusCode.Error, "Workflow command failed");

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
                    run.CommandKey,
                    run.InstanceId
                );
                throw new InvalidOperationException($"Unexpected result type: {result.GetType().Name}");
        }
    }

    private IActionResult OutcomeProblem(StepOutcome outcome, StepRun run, Activity? activity)
    {
        switch (outcome)
        {
            case StepOutcome.UnresolvedRead { Failure: var readFailure }:
                if (readFailure.StatusCode == HttpStatusCode.NotFound)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, "Data element unavailable");
                    return Problem(
                        title: "Data element unavailable",
                        detail: $"Storage could not return data element {readFailure.Element.Id} and has no matching save for this step.",
                        statusCode: StatusCodes.Status500InternalServerError
                    );
                }

                activity?.SetStatus(ActivityStatusCode.Error, "Stale read");
                activity?.SetTag("error.type", "stale_read");
                return NonRetryableProblem(
                    "Stale Read",
                    $"Data element {readFailure.Element.Id} changed after the callback state was captured and Storage has no matching save for this step.",
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.ServiceTaskResultTooLong:
                _logger.LogError(
                    "Service task result exceeds {Limit} characters. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    ServiceTaskVerdictFormat.MaxLength,
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
                activity?.SetStatus(ActivityStatusCode.Error, "Service task result too long");
                activity?.SetTag("error.type", "service_task_result_too_long");
                return NonRetryableProblem(
                    "ServiceTaskResultTooLong",
                    $"The serialized service task result exceeds Storage's limit of {ServiceTaskVerdictFormat.MaxLength} characters. Use a shorter EndTask action.",
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.DataAbandoned:
                _logger.LogError(
                    "Data abandonment detected during callback. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
                activity?.SetStatus(ActivityStatusCode.Error, "Data abandonment detected");
                return NonRetryableProblem(
                    "Data Abandonment",
                    "Data abandonment detected during callback.",
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.ChangeNotSavable notSavable:
                return InstanceChangeNotSavableProblem(
                    notSavable.Exception,
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId,
                    activity
                );

            case StepOutcome.StaleSave staleSave:
                _logger.LogError(
                    staleSave.Exception,
                    "Storage rejected workflow callback save with 412 Precondition Failed. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
                activity?.SetStatus(ActivityStatusCode.Error, "Stale callback state");
                return NonRetryableProblem(
                    "StoragePreconditionFailedException",
                    "Storage rejected workflow callback save with 412 Precondition Failed. The workflow callback state is stale.",
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.CallerResultForbidden callerResultForbidden:
                _logger.LogError(
                    "Storage refused a workflow callback save with 403 Forbidden after an authentication override. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
                activity?.SetStatus(
                    ActivityStatusCode.Error,
                    "Step result sent with an overridden authentication method"
                );
                return NonRetryableProblem(
                    nameof(InstanceMutationCallerResultForbiddenException),
                    callerResultForbidden.Exception.Message,
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.StorageForbidden forbidden:
                _logger.LogError(
                    "{Rejection} CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    forbidden.Rejection,
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
                ReportServiceOwnerDenial(run.CommandKey, run.InstanceId, activity);
                activity?.SetStatus(ActivityStatusCode.Error, forbidden.Rejection);

                // Authorization outages can also produce a denial. The engine stops retrying on 403.
                return Problem(
                    title: nameof(PlatformHttpException),
                    detail: forbidden.Rejection,
                    statusCode: StatusCodes.Status500InternalServerError
                );

            default:
                throw new UnreachableException($"Unknown step outcome: {outcome.GetType().Name}");
        }
    }

    // A service-owner 403 reads as a platform failure but is usually a policy gap. It is logged and tagged separately so
    // ops can tell a policy change from a redrive. The app's own metadata names the app, because route values are
    // caller-supplied.
    private void ReportServiceOwnerDenial(string commandKey, InstanceIdentifier instanceId, Activity? activity)
    {
        activity?.SetTag(Telemetry.InternalLabels.ServiceOwnerAuthorizationDenied, true);
        activity?.SetTag("error.type", "service_owner_authorization_denied");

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
            activity?.SetStatus(ActivityStatusCode.Error, ServiceOwnerDenied);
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
        StepRun run,
        string state,
        string? autoAdvanceAction
    ) =>
        _serviceProvider
            .GetRequiredService<ServiceTaskRelay>()
            .Continue(
                continuation,
                new ServiceTaskRelayRequest
                {
                    AppId = run.AppId,
                    InstanceId = run.InstanceId,
                    Payload = run.Payload,
                    Actor = run.Actor,
                    DataAccessor = run.UnitOfWork,
                    State = state,
                    AutoAdvanceAction = autoAdvanceAction,
                },
                run.CancellationToken
            );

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

    private const string CommittedResultMissingCode = "ServiceTaskCommittedResultMissing";

    private const string LookupRejection =
        "Storage rejected the lookup of the workflow callback's save with 403 Forbidden.";

    private const string SaveRejection = "Storage rejected workflow callback save with 403 Forbidden.";

    private async Task<StepOutcome> Run(StepRun run)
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

        _logger.LogInformation(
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
                _logger.LogDebug(
                    "Workflow callback had no Storage mutation to save. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                    run.CommandKey,
                    run.InstanceId,
                    run.TaskId
                );
            }
            else if (outcome.Kind == WorkflowAggregateSaveKind.Replayed)
            {
                _logger.LogInformation(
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
            _logger.LogInformation(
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
        _logger.Log(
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

    private sealed record StepRun(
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

    private abstract record StepOutcome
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
}
