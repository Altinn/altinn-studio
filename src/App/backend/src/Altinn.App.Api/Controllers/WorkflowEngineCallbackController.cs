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
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Api.Controllers;

/// <summary>
/// Controller for handling workflow engine callbacks. Authenticated via the WorkflowEngineCallback scheme:
/// the engine replays the app-minted JWT (bound to this instance) in the Authorization: Bearer header.
/// </summary>
[ApiController]
[Authorize(AuthenticationSchemes = WorkflowEngineCallbackDefaults.AuthenticationScheme)]
[Route("{org}/{app}/instances/{instanceOwnerPartyId:int}/{instanceGuid:guid}/workflow-engine-callbacks")]
internal class WorkflowEngineCallbackController : ControllerBase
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
                "State blob is missing from the payload of workflow command {altinn.process.callback.command} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
                LogSanitizer.Sanitize(commandKey),
                instanceId.InstanceOwnerPartyId,
                instanceId.InstanceGuid
            );
            activity?.Errored("missing_state", "Missing state blob");
            return NonRetryableProblem(
                "Missing State",
                "State blob is missing from callback payload.",
                StatusCodes.Status422UnprocessableEntity
            );
        }

        if (payload.StepId == Guid.Empty)
        {
            _logger.LogError(
                "Step ID is missing from the payload of workflow command {altinn.process.callback.command} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
                LogSanitizer.Sanitize(commandKey),
                instanceId.InstanceOwnerPartyId,
                instanceId.InstanceGuid
            );
            activity?.Errored("missing_step_id", "Missing step ID");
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
                    "Failed to decrypt the payload of workflow command {altinn.process.callback.command} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
                    LogSanitizer.Sanitize(commandKey),
                    instanceId.InstanceOwnerPartyId,
                    instanceId.InstanceGuid
                );
                activity?.Errored("invalid_command_payload", "Invalid command payload");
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
                instanceId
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
                return DeferUnreadable(payload, e.Message, e, commandKey, instanceId);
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
            return DeferUnreadable(payload, e.Message, e, commandKey, instanceId);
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
            return ServiceOwnerDenialProblem(command.GetKey(), instanceId, ex, activity);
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
                    ? _workflowCallbackStateService.SealState(state with { Mailboxes = context.StateCarry.Mailboxes })
                    : context.Payload.State;
                return Ok(new AppCallbackResponse { State = signedState });
            case DeferredWorkflowEngineCommandResult { CallbackUnreadable: true, Reason: { } reason }:
                return DeferUnreadable(context.Payload, reason, cause: null, command.GetKey(), context.InstanceId);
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

                return Ok(new AppCallbackResponse { State = updatedState });
            }

            case DeferredWorkflowEngineCommandResult { CallbackUnreadable: true, Reason: { } reason }:
                return DeferUnreadable(run.Payload, reason, cause: null, run.CommandKey, run.InstanceId);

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
                        "Workflow command {altinn.process.callback.command} in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} deferred after "
                            + "changing {altinn.instance.changed_data_elements.count} data element(s). A deferral is "
                            + "stateless: move the work that records data into its own step.",
                        run.CommandKey,
                        run.TaskId,
                        run.InstanceId.InstanceOwnerPartyId,
                        run.InstanceId.InstanceGuid,
                        deferredChanges.AllChanges.Count
                    );
                    activity?.Errored("deferral_with_changes", "Deferring handler modified instance data");
                    return NonRetryableProblem(
                        "Deferral With Data Changes",
                        "A deferring handler must not modify instance data — a deferral is stateless. "
                            + "Move the work that records data into its own pipeline step.",
                        StatusCodes.Status422UnprocessableEntity
                    );
                }

                _logger.LogInformation(
                    "Workflow command {altinn.process.callback.command} in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} deferred",
                    run.CommandKey,
                    run.TaskId,
                    run.InstanceId.InstanceOwnerPartyId,
                    run.InstanceId.InstanceGuid
                );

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
                throw new InvalidOperationException(
                    $"Workflow command '{run.CommandKey}' returned an unexpected result type: {result.GetType().Name}"
                );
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
        if (failed is { ExceptionEscaped: true, Exception: DataElementContentConflictException contentConflict })
        {
            return Conflict(InstanceStateConflictResult.Create(contentConflict));
        }

        if (failed.ServiceOwnerAuthorizationDenied)
        {
            ReportServiceOwnerDenial(commandKey, instanceId, failed.ErrorMessage, failed.Exception, activity);
        }
        else
        {
            activity?.Errored("workflow_command_failed", "Workflow command failed");
            LogCommandFailure(failed, commandKey, instanceId, taskId);
        }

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
            "Failed to restore the callback state of workflow command {altinn.process.callback.command} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
            commandKey,
            instanceId.InstanceOwnerPartyId,
            instanceId.InstanceGuid
        );
        activity?.Errored("invalid_callback_state", "Invalid callback state");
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
                    activity?.Errored("data_element_unavailable", "Data element unavailable");
                    return Problem(
                        title: "Data element unavailable",
                        detail: $"Storage could not return data element {readFailure.Element.Id} and has no matching save for this step.",
                        statusCode: StatusCodes.Status500InternalServerError
                    );
                }

                activity?.Errored("stale_read", "Stale read");
                return NonRetryableProblem(
                    "Stale Read",
                    $"Data element {readFailure.Element.Id} changed after the callback state was captured and Storage has no matching save for this step.",
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.ServiceTaskResultTooLong:
                _logger.LogError(
                    "Service task result of workflow command {altinn.process.callback.command} in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} exceeds Storage's length limit",
                    run.CommandKey,
                    run.TaskId,
                    run.InstanceId.InstanceOwnerPartyId,
                    run.InstanceId.InstanceGuid
                );
                activity?.Errored("service_task_result_too_long", "Service task result too long");
                return NonRetryableProblem(
                    "ServiceTaskResultTooLong",
                    $"The serialized service task result exceeds Storage's limit of {ServiceTaskVerdictFormat.MaxLength} characters. Use a shorter EndTask action.",
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.DataAbandoned:
                _logger.LogError(
                    "Workflow command {altinn.process.callback.command} in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} abandoned its data",
                    run.CommandKey,
                    run.TaskId,
                    run.InstanceId.InstanceOwnerPartyId,
                    run.InstanceId.InstanceGuid
                );
                activity?.Errored("data_abandoned", "Data abandonment detected");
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
                    "Storage rejected the save of workflow command {altinn.process.callback.command} in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} with 412 Precondition Failed",
                    run.CommandKey,
                    run.TaskId,
                    run.InstanceId.InstanceOwnerPartyId,
                    run.InstanceId.InstanceGuid
                );
                activity?.Errored("stale_callback_state", "Stale callback state");
                return NonRetryableProblem(
                    "StoragePreconditionFailedException",
                    "Storage rejected workflow callback save with 412 Precondition Failed. The workflow callback state is stale.",
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.CallerResultForbidden callerResultForbidden:
                _logger.LogError(
                    callerResultForbidden.Exception,
                    "Storage refused the save of workflow command {altinn.process.callback.command} in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} with 403 Forbidden after an authentication override",
                    run.CommandKey,
                    run.TaskId,
                    run.InstanceId.InstanceOwnerPartyId,
                    run.InstanceId.InstanceGuid
                );
                activity?.Errored(
                    "caller_result_forbidden",
                    "Step result sent with an overridden authentication method"
                );
                return NonRetryableProblem(
                    nameof(InstanceMutationCallerResultForbiddenException),
                    callerResultForbidden.Exception.Message,
                    StatusCodes.Status422UnprocessableEntity
                );

            case StepOutcome.StorageForbidden forbidden:
                ReportServiceOwnerDenial(
                    run.CommandKey,
                    run.InstanceId,
                    forbidden.Rejection,
                    forbidden.Exception,
                    activity
                );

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

    // The reason code and message say what failed, and the exception, when there is one, why.
    private void LogCommandFailure(
        FailedWorkflowEngineCommandResult failed,
        string commandKey,
        InstanceIdentifier instanceId,
        string? taskId
    )
    {
        const string Message =
            "Workflow command {altinn.process.callback.command} failed in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid}";
        // The engine runs a retryable failure again, so only a permanent one is an error.
        LogLevel level = failed.NonRetryable ? LogLevel.Error : LogLevel.Warning;
        if (failed.ReasonCode is { } reasonCode)
        {
            _logger.Log(
                level,
                failed.Exception,
                Message + " with {error.type}: {altinn.failure.reason}",
                commandKey,
                taskId,
                instanceId.InstanceOwnerPartyId,
                instanceId.InstanceGuid,
                reasonCode,
                failed.ErrorMessage
            );
        }
        else
        {
            _logger.Log(
                level,
                failed.Exception,
                Message + ": {altinn.failure.reason}",
                commandKey,
                taskId,
                instanceId.InstanceOwnerPartyId,
                instanceId.InstanceGuid,
                failed.ErrorMessage
            );
        }
    }

    // A service-owner 403 reads as a platform failure but is usually a policy gap. It is logged and tagged separately so
    // ops can tell a policy change from a redrive. The app's own metadata names the app, because route values are
    // caller-supplied.
    private void ReportServiceOwnerDenial(
        string commandKey,
        InstanceIdentifier instanceId,
        string reason,
        Exception? exception,
        Activity? activity
    )
    {
        activity?.SetTag(Telemetry.InternalLabels.ServiceOwnerAuthorizationDenied, true);
        activity?.Errored("service_owner_authorization_denied", ServiceOwnerDenied);

        Immutable.ApplicationMetadata appMetadata = _serviceProvider
            .GetRequiredService<IAppFiles>()
            .ApplicationMetadata;

        _logger.LogError(
            exception,
            "Workflow command {altinn.process.callback.command} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} was denied as the service owner: {altinn.failure.reason}",
            commandKey,
            instanceId.InstanceOwnerPartyId,
            instanceId.InstanceGuid,
            $"{reason.TrimEnd('.')}. {ServiceOwnerAuthorizationDiagnostics.Describe(appMetadata)}"
        );
    }

    // Authorization outages can also produce a denial, so the engine gets a retryable 500.
    private ObjectResult ServiceOwnerDenialProblem(
        string commandKey,
        InstanceIdentifier instanceId,
        Exception exception,
        Activity? activity
    )
    {
        ReportServiceOwnerDenial(commandKey, instanceId, exception.Message, exception, activity);
        return Problem(
            title: nameof(PlatformHttpException),
            detail: ServiceOwnerDenied,
            statusCode: StatusCodes.Status500InternalServerError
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
            return DeferUnreadable(payload, e.Message, e, ProcessingStatusAcquirer.Key, instanceId);
        }
        catch (WorkflowCallbackStateException e)
        {
            return InvalidState(e, ProcessingStatusAcquirer.Key, instanceId, activity);
        }
        // The acquire also saves to Storage as the service owner, so a 403 on it gets the same diagnosis and reaches
        // the engine as a retryable 500.
        catch (Exception e) when (ServiceOwnerAuthorizationDiagnostics.IsForbidden(e))
        {
            return ServiceOwnerDenialProblem(ProcessingStatusAcquirer.Key, instanceId, e, activity);
        }

        switch (acquisition)
        {
            case ProcessingStatusAcquisition.Acquired acquired:
                return Ok(new AppCallbackResponse { State = acquired.State });

            case ProcessingStatusAcquisition.Superseded superseded:
                _logger.LogInformation(
                    "Process/next acquire for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} lost to a newer change with status {http.response.status_code} and completes without a transition",
                    instanceId.InstanceOwnerPartyId,
                    instanceId.InstanceGuid,
                    (int)superseded.Exception.Response.StatusCode
                );
                return Ok(new AppCallbackResponse { State = state });

            case ProcessingStatusAcquisition.Rejected rejected:
                _logger.LogError(
                    "Workflow command {altinn.process.callback.command} failed for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} with {error.type}: {altinn.failure.reason}",
                    ProcessingStatusAcquirer.Key,
                    instanceId.InstanceOwnerPartyId,
                    instanceId.InstanceGuid,
                    rejected.ExceptionType,
                    rejected.Message
                );
                activity?.Errored("processing_status_rejected", "Processing status rejected");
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
            "Workflow command {altinn.process.callback.command} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} is missing the Collection-Key header required for process-next continuation",
            commandKey,
            instanceId.InstanceOwnerPartyId,
            instanceId.InstanceGuid
        );
        activity?.Errored("missing_collection_key", "Missing Collection-Key header");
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
            "Workflow command {altinn.process.callback.command} in task {altinn.process.task.id} of instance {altinn.instance.owner.party.id}/{altinn.instance.guid} changed the instance in a way that cannot be saved",
            commandKey,
            taskId,
            instanceId.InstanceOwnerPartyId,
            instanceId.InstanceGuid
        );
        activity?.Errored("instance_change_not_savable", "Instance change cannot be saved");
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
        InstanceIdentifier instanceId
    )
    {
        _logger.LogWarning(
            cause,
            "This pod cannot read workflow command {altinn.process.callback.command} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid} and leaves it to a pod that can "
                + "(final wait check: {altinn.process.callback.is_final_wait_check}): {altinn.failure.reason}",
            LogSanitizer.Sanitize(commandKey),
            instanceId.InstanceOwnerPartyId,
            instanceId.InstanceGuid,
            payload.IsFinalWaitCheck,
            LogSanitizer.Sanitize(reason)
        );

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
