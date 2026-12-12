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
            return DeferUnreadable(
                payload,
                $"This pod has no command '{commandKey}'.",
                cause: null,
                commandKey,
                instanceId,
                activity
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
        catch (WorkflowCallbackUnreadableException e)
        {
            return DeferUnreadable(payload, e.Message, e, commandKey, instanceId, activity);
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
        WorkflowEngineCommandResult result;
        try
        {
            result = await command.Execute(
                new WorkflowEngineCommandContext
                {
                    AppId = appId,
                    InstanceId = instanceId,
                    InstanceDataMutator = instanceDataUnitOfWork,
                    CancellationToken = cancellationToken,
                    Payload = payload,
                    Actor = actor,
                    StateCarry = stateCarry,
                }
            );
        }
        // A command that lets a 403 escape, such as from app code it runs, gets the same diagnosis as one that
        // reports it. The exception still reaches the engine as a retryable 500, like any other a command throws.
        catch (Exception ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
        {
            ReportServiceOwnerDenial(command.GetKey(), instanceId, activity);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }

        switch (result)
        {
            case SuccessfulWorkflowEngineCommandResult success:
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

                try
                {
                    DataElementChanges changes = instanceDataUnitOfWork.GetDataElementChanges(false);
                    // StepId is stable across retries and prevents duplicate Storage mutations.
                    WorkflowAggregateSaveOutcome saveOutcome = await instanceDataUnitOfWork.SaveWorkflowOwnedAggregate(
                        changes,
                        payload.StepId.ToString(),
                        cancellationToken
                    );
                    if (saveOutcome == WorkflowAggregateSaveOutcome.NothingToSave)
                    {
                        _logger.LogDebug(
                            "Workflow callback had no Storage mutation to save. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                            commandKey,
                            instanceId,
                            currentTaskId
                        );
                    }
                }
                catch (InstanceMutationReplayedException ex)
                {
                    _logger.LogInformation(
                        ex,
                        "Storage replayed workflow callback mutation. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                        commandKey,
                        instanceId,
                        currentTaskId
                    );
                }
                catch (InstanceChangeNotSavableException ex)
                {
                    return InstanceChangeNotSavableProblem(ex, commandKey, instanceId, currentTaskId, activity);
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
                    return NonRetryableProblem(
                        "StoragePreconditionFailedException",
                        "Storage rejected workflow callback save with 412 Precondition Failed. The workflow callback state is stale.",
                        StatusCodes.Status422UnprocessableEntity
                    );
                }
                catch (PlatformHttpException ex) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(ex))
                {
                    const string rejection = "Storage rejected workflow callback save with 403 Forbidden.";
                    _logger.LogError(
                        ex,
                        rejection + " CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}.",
                        command.GetKey(),
                        instanceId,
                        currentTaskId
                    );
                    ReportServiceOwnerDenial(command.GetKey(), instanceId, activity);
                    activity?.SetStatus(ActivityStatusCode.Error, rejection);

                    // Retryable, like a 403 inside a command. Storage also answers 403 when Altinn Authorization
                    // fails to reach a decision, and its response does not distinguish that from a missing grant, so
                    // a permanent failure would fail every in-flight step during an Authorization outage. Storage
                    // authorizes before it commits anything, so the same step saves once the cause is gone. The
                    // answer is a 500 and not Storage's 403 because the engine's default retry strategy stops on
                    // a 403.
                    return Problem(
                        title: ex.GetType().Name,
                        detail: rejection,
                        statusCode: StatusCodes.Status500InternalServerError
                    );
                }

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
                if (failed.Exception is DataElementContentConflictException contentConflict)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, "Data element content conflict");
                    return Conflict(InstanceStateConflictResult.Create(contentConflict));
                }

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
        catch (WorkflowCallbackUnreadableException e)
        {
            return DeferUnreadable(payload, e.Message, e, ProcessingStatusAcquirer.Key, instanceId, activity);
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

    // A newer version of the app may have planned or written what this pod cannot read, so the engine runs the step
    // again until it reaches a pod that can. The state goes back as it came, unread.
    private IActionResult DeferUnreadable(
        AppCallbackPayload payload,
        string reason,
        Exception? cause,
        string commandKey,
        InstanceIdentifier instanceId,
        Activity? activity
    )
    {
        _logger.LogWarning(
            cause,
            "This pod cannot read the workflow callback and leaves it to a pod that can. CommandKey: {CommandKey}, Instance: {InstanceId}, FinalWaitCheck: {FinalWaitCheck}, Reason: {Reason}",
            commandKey,
            instanceId,
            payload.IsFinalWaitCheck,
            reason
        );
        activity?.SetStatus(ActivityStatusCode.Error, "Unreadable callback");

        if (UnreadableCallback.Defer(payload, reason) is DeferredWorkflowEngineCommandResult deferred)
        {
            return Ok(
                new AppCallbackResponse
                {
                    State = payload.State,
                    Defer = new AppCallbackDeferral { Delay = deferred.Delay, Reason = deferred.Reason },
                }
            );
        }

        return Problem(
            title: UnreadableCallback.ExceptionType,
            detail: reason,
            statusCode: StatusCodes.Status500InternalServerError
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
