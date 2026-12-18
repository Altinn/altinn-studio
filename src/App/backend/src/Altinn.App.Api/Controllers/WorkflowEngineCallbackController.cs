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
    private readonly WorkflowStepCommit _stepCommit;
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
        _stepCommit = new WorkflowStepCommit(logger);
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
            return DeferUnreadable(
                payload,
                $"This pod has no command '{commandKey}'.",
                cause: null,
                commandKey,
                instanceId,
                activity
            );
        }

        if (command is ISnapshotCommand snapshot)
        {
            WorkflowCallbackState state;
            try
            {
                state = _workflowCallbackStateService.ReadState(instanceId, payload.State);
            }
            catch (WorkflowCallbackUnreadableException e)
            {
                return DeferUnreadable(payload, e.Message, e, commandKey, instanceId, activity);
            }
            catch (WorkflowCallbackStateException e)
            {
                return InvalidState(e, command.GetKey(), instanceId, activity);
            }

            var context = new SnapshotCommandContext
            {
                Instance = state.CopyInstance(),
                StateCarry = new WorkflowCallbackStateCarry(state),
                AppId = appId,
                InstanceId = instanceId,
                Actor = actor,
                Payload = payload,
                CancellationToken = cancellationToken,
            };
            return await ExecuteSnapshot(snapshot, context, state, activity);
        }

        if (command is not IUnitOfWorkCommand unitOfWorkCommand)
        {
            throw new UnreachableException($"Command '{commandKey}' has unsupported type {command.GetType().Name}.");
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
            return InvalidState(e, command.GetKey(), instanceId, activity);
        }

        var run = new StepRun(
            unitOfWorkCommand,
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
            outcome = await _stepCommit.Run(run);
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

    private async Task<IActionResult> ExecuteSnapshot(
        ISnapshotCommand command,
        SnapshotCommandContext context,
        WorkflowCallbackState state,
        Activity? activity
    )
    {
        WorkflowEngineCommandResult result = await command.Execute(context);
        switch (result)
        {
            case SuccessfulWorkflowEngineCommandResult { ProcessNextContinuation: null, ServiceTaskContinuation: null }:
                string? signedState = context.StateCarry.HasChanges
                    ? _workflowCallbackStateService.SealState(
                        state with
                        {
                            Mailboxes = context.StateCarry.Mailboxes,
                            NotificationShipment = context.StateCarry.NotificationShipment,
                        }
                    )
                    : context.Payload.State;
                activity?.SetStatus(ActivityStatusCode.Ok);
                return Ok(new AppCallbackResponse { State = signedState });
            case DeferredWorkflowEngineCommandResult { CallbackUnreadable: true, Reason: { } reason }:
                return DeferUnreadable(
                    context.Payload,
                    reason,
                    cause: null,
                    command.GetKey(),
                    context.InstanceId,
                    activity
                );
            case DeferredWorkflowEngineCommandResult deferred:
                // A snapshot command saves nothing, so a deferral only has to echo the incoming state.
                activity?.SetStatus(ActivityStatusCode.Ok);
                return Ok(
                    new AppCallbackResponse
                    {
                        State = context.Payload.State,
                        Defer = new AppCallbackDeferral { Delay = deferred.Delay, Reason = deferred.Reason },
                    }
                );
            case FailedWorkflowEngineCommandResult failed:
                return CommandFailure(
                    failed,
                    command.GetKey(),
                    context.InstanceId,
                    context.Instance.Process?.CurrentTask?.ElementId,
                    activity
                );
            default:
                throw new UnreachableException(
                    $"Snapshot command '{command.GetKey()}' returned an unsupported result: {result.GetType().Name}."
                );
        }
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

            case DeferredWorkflowEngineCommandResult { CallbackUnreadable: true, Reason: { } reason }:
                return DeferUnreadable(run.Payload, reason, cause: null, run.CommandKey, run.InstanceId, activity);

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
                return CommandFailure(failed, run.CommandKey, run.InstanceId, run.TaskId, activity);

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

    private IActionResult CommandFailure(
        FailedWorkflowEngineCommandResult failed,
        string commandKey,
        InstanceIdentifier instanceId,
        string? taskId,
        Activity? activity
    )
    {
        if (failed.Exception is DataElementContentConflictException contentConflict)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "Data element content conflict");
            return Conflict(InstanceStateConflictResult.Create(contentConflict));
        }

        _logger.LogError(
            "Callback handler failed. CommandKey: {CommandKey}, Instance: {InstanceId}, Task: {TaskId}, Error: {ErrorMessage}, ExceptionType: {ExceptionType}",
            commandKey,
            instanceId,
            taskId,
            failed.ErrorMessage,
            failed.ExceptionType
        );

        if (failed.ServiceOwnerAuthorizationDenied)
        {
            ReportServiceOwnerDenial(commandKey, instanceId, activity);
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
    }

    private IActionResult InvalidState(
        WorkflowCallbackStateException e,
        string commandKey,
        InstanceIdentifier instanceId,
        Activity? activity
    )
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
        catch (WorkflowCallbackUnreadableException e)
        {
            return DeferUnreadable(payload, e.Message, e, ProcessingStatusAcquirer.Key, instanceId, activity);
        }
        catch (WorkflowCallbackStateException e)
        {
            return InvalidState(e, ProcessingStatusAcquirer.Key, instanceId, activity);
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

    // A newer version of the app may have planned or written what this pod cannot read, so the engine runs the step
    // again until it reaches a pod that can. The state goes back as it came.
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
            LogSanitizer.Sanitize(commandKey),
            instanceId,
            payload.IsFinalWaitCheck,
            LogSanitizer.Sanitize(reason)
        );
        activity?.SetStatus(ActivityStatusCode.Ok);

        DeferredWorkflowEngineCommandResult deferred = UnreadableCallback.Defer(payload, reason);
        return Ok(
            new AppCallbackResponse
            {
                State = payload.State,
                Defer = new AppCallbackDeferral { Delay = deferred.Delay, Reason = deferred.Reason },
            }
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
