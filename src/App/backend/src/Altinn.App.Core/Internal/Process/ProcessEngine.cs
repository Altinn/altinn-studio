using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Action;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Features.Signing;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.Base;
using Altinn.App.Core.Internal.Sign;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.Result;
using Altinn.App.Core.Models.UserAction;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProcessNextRequest = Altinn.App.Core.Models.Process.ProcessNextRequest;

namespace Altinn.App.Core.Internal.Process;

/// <summary>
/// Default implementation of the <see cref="IProcessEngine"/>
/// </summary>
internal class ProcessEngine : IProcessEngine
{
    private readonly IProcessReader _processReader;
    private readonly IProcessNavigator _processNavigator;
    private readonly UserActionService _userActionService;
    private readonly Telemetry? _telemetry;
    private readonly IAuthenticationContext _authenticationContext;
    private readonly InstanceDataUnitOfWorkInitializer _instanceDataUnitOfWorkInitializer;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IProcessEngineAuthorizer _processEngineAuthorizer;
    private readonly ILogger<ProcessEngine> _logger;
    private readonly IValidationService _validationService;
    private readonly WorkflowCallbackStateService _workflowCallbackStateService;
    private readonly IWorkflowEngineService _workflowEngineService;
    private readonly IInstanceClientWithStorageMetadata _instanceClient;
    private readonly TaskFormDataFinalizer _taskFormDataFinalizer;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessEngine"/> class.
    /// </summary>
    public ProcessEngine(
        IProcessReader processReader,
        IProcessNavigator processNavigator,
        UserActionService userActionService,
        IAuthenticationContext authenticationContext,
        IServiceProvider serviceProvider,
        IProcessEngineAuthorizer processEngineAuthorizer,
        IValidationService validationService,
        IWorkflowEngineService workflowEngineService,
        ILogger<ProcessEngine> logger,
        Telemetry? telemetry = null
    )
    {
        _processReader = processReader;
        _processNavigator = processNavigator;
        _userActionService = userActionService;
        _telemetry = telemetry;
        _authenticationContext = authenticationContext;
        _processEngineAuthorizer = processEngineAuthorizer;
        _validationService = validationService;
        _logger = logger;
        _workflowEngineService = workflowEngineService;
        _workflowCallbackStateService = serviceProvider.GetRequiredService<WorkflowCallbackStateService>();
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
        _instanceDataUnitOfWorkInitializer = serviceProvider.GetRequiredService<InstanceDataUnitOfWorkInitializer>();
        _instanceClient = serviceProvider.GetRequiredService<IInstanceClientWithStorageMetadata>();
        _taskFormDataFinalizer = serviceProvider.GetRequiredService<TaskFormDataFinalizer>();
        _timeProvider = serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    public async Task<ProcessChangeResult> CreateInitialProcessState(ProcessStartRequest request)
    {
        using var activity = _telemetry?.StartProcessStartActivity(request.Instance);

        if (request.Instance.Process != null)
        {
            var result = new ProcessChangeResult()
            {
                Success = false,
                ErrorMessage = "Process is already started. Use next.",
                ErrorType = ProcessErrorType.Conflict,
            };
            activity?.SetProcessChangeResult(result);
            return result;
        }

        string validStartElement;
        try
        {
            validStartElement = ProcessHelper.GetValidStartEventOrError(
                request.StartEventId,
                _processReader.GetStartEventIds()
            );
        }
        catch (ProcessException e)
        {
            var result = new ProcessChangeResult()
            {
                Success = false,
                ErrorMessage = e.Message,
                ErrorType = ProcessErrorType.Conflict,
            };
            activity?.SetProcessChangeResult(result);
            return result;
        }

        // start process
        ProcessStateChange? startChange = await ProcessStart(request.Instance, validStartElement);
        InstanceEvent? startEvent = startChange?.Events?[0].CopyValues();
        // A gateway after the start event sees the language the first task's workflow callbacks get, and reads data
        // as the app, like the gateways of every transition after it.
        InstanceDataUnitOfWork dataAccessor = await _instanceDataUnitOfWorkInitializer.Init(
            request.Instance,
            StorageVersionMetadata.Empty,
            taskId: null,
            language: await _authenticationContext.Current.GetLanguage(request.Language),
            StorageAuthenticationMethod.ServiceOwner()
        );
        ProcessStateChange? nextChange = await MoveProcessStateToNextAndGenerateEvents(dataAccessor);
        InstanceEvent? goToNextEvent = nextChange?.Events?[0].CopyValues();
        List<InstanceEvent> events = [];
        if (startEvent is not null)
        {
            events.Add(startEvent);
        }

        if (goToNextEvent is not null)
        {
            events.Add(goToNextEvent);
        }

        ProcessStateChange processStateChange = new()
        {
            OldProcessState = startChange?.OldProcessState,
            NewProcessState = nextChange?.NewProcessState,
            Events = events,
        };

        _telemetry?.ProcessStarted();

        var changeResult = new ProcessChangeResult() { Success = true, ProcessStateChange = processStateChange };
        activity?.SetProcessChangeResult(changeResult);
        return changeResult;
    }

    /// <inheritdoc/>
    public async Task<Instance> SubmitInitialProcessState(
        Instance instance,
        StorageVersionMetadata versions,
        ProcessStateChange processStateChange,
        bool isInstantiation = false,
        Dictionary<string, string>? prefill = null,
        InstantiationNotification? notification = null,
        string? language = null,
        CancellationToken cancellationToken = default
    )
    {
        // Capture instance + form data state for transport to the workflow engine
        string state;
        try
        {
            string? taskId = instance.Process?.CurrentTask?.ElementId;
            InstanceDataUnitOfWork unitOfWork = await _instanceDataUnitOfWorkInitializer.Init(
                instance,
                versions,
                taskId,
                language: null,
                StorageAuthenticationMethod.ServiceOwner()
            );
            state = await _workflowCallbackStateService.CaptureState(unitOfWork);
        }
        catch (DataElementContentConflictException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw WorkflowSubmissionFailedException.NotAccepted(
                "Runtime failed to prepare callback state before submitting the initial process workflow.",
                innerException: ex
            );
        }

        ProcessNextWorkflowResult result = await _workflowEngineService.EnqueueAndWaitForInitialProcessState(
            instance,
            versions,
            processStateChange,
            state,
            isInstantiation,
            prefill: prefill,
            notification: notification,
            language: language,
            cancellationToken: cancellationToken
        );
        if (result.Failure is not { } failure)
        {
            return result.Instance;
        }

        throw new WorkflowExecutionFailedException(
            result.Instance,
            failure.WorkflowFailure,
            failure.ProcessStateCommitted,
            CreateWorkflowFailureMessage(failure.WorkflowFailure)
        );
    }

    /// <inheritdoc/>
    public async Task<ProcessChangeResult> Next(
        ProcessNextRequest request,
        CancellationToken cancellationToken = default
    )
    {
        Instance instance = request.Instance;

        using Activity? activity = _telemetry?.StartProcessNextActivity(instance, request.Action);

        ProcessChangeResult result = await ProcessNext(request, cancellationToken);
        if (result.Success && result.MutatedInstance is null)
        {
            throw new ProcessException(
                "ProcessNext returned successfully, but ProcessChangeResult.MutatedInstance is null. Conundrum."
            );
        }

        activity?.SetProcessChangeResult(result);
        return result;
    }

    /// <inheritdoc/>
    public async Task<ProcessChangeResult> ResumeCurrentTask(
        ProcessNextRequest request,
        CancellationToken cancellationToken = default
    )
    {
        Instance instance = request.Instance;

        using Activity? activity = _telemetry?.StartProcessNextActivity(instance, "resume");

        if (
            !TryGetCurrentTaskIdAndAltinnTaskType(
                instance,
                out CurrentTaskIdAndAltinnTaskType? currentTaskIdAndAltinnTaskType,
                out ProcessChangeResult? invalidProcessStateError
            )
        )
        {
            activity?.SetProcessChangeResult(invalidProcessStateError);
            return invalidProcessStateError;
        }

        (string currentTaskId, string altinnTaskType) = currentTaskIdAndAltinnTaskType;

        bool authorized = await _processEngineAuthorizer.AuthorizeProcessNext(
            instance,
            request.Action,
            cancellationToken
        );

        if (!authorized)
        {
            var result = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Unauthorized,
                ErrorMessage =
                    $"User is not authorized to resume the current task. Task ID: {LogSanitizer.Sanitize(currentTaskId)}. Task type: {LogSanitizer.Sanitize(altinnTaskType)}.",
            };
            activity?.SetProcessChangeResult(result);
            return result;
        }

        // The same status the instance read shows the client, so a task shown as failed is the task that can be
        // resumed here.
        WorkflowTaskStatus workflowStatus = await _workflowEngineService.ResolveWorkflowTaskStatus(
            instance,
            cancellationToken
        );

        if (workflowStatus.Status == WorkflowActivityStatus.Processing)
        {
            ProcessChangeResult retryingResult = CreateCurrentTaskWorkflowBlockedResult(ProcessNextState.Retrying);
            activity?.SetProcessChangeResult(retryingResult);
            return retryingResult;
        }

        // No workflow to resume: process/next starts the task again.
        if (workflowStatus.ServiceTaskWithoutWorkflow)
        {
            ProcessChangeResult nextResult = await ProcessNext(request with { Action = null }, cancellationToken);
            activity?.SetProcessChangeResult(nextResult);
            return nextResult;
        }

        if (
            workflowStatus.Status != WorkflowActivityStatus.Failed
            || (workflowStatus.Failure?.RetryTargetWorkflowId ?? workflowStatus.Failure?.WorkflowId)
                is not Guid failedWorkflowId
        )
        {
            var result = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorTitle = "Task does not need to be resumed.",
                ErrorMessage = "The current task does not have a failed workflow that can be resumed.",
            };
            activity?.SetProcessChangeResult(result);
            return result;
        }

        ProcessNextWorkflowResult workflowResult = await _workflowEngineService.ResumeAndWaitForWorkflow(
            instance,
            failedWorkflowId,
            cancellationToken
        );

        if (workflowResult.Failure is { } failure)
        {
            var failureResult = new ProcessChangeResult(workflowResult.Instance, workflowResult.InstanceVersions)
            {
                Success = false,
                ErrorType = ProcessErrorType.Internal,
                ErrorTitle = "Something went wrong while resuming the current task.",
                ErrorMessage = CreateWorkflowFailureMessage(failure.WorkflowFailure),
                WorkflowFailure = failure.WorkflowFailure,
                ProcessStateOnFailure = failure.ProcessStateCommitted ? workflowResult.Instance.Process : null,
            };
            activity?.SetProcessChangeResult(failureResult);
            return failureResult;
        }

        var changeResult = new ProcessChangeResult(workflowResult.Instance, workflowResult.InstanceVersions)
        {
            Success = true,
            ProcessStateChange = new ProcessStateChange
            {
                OldProcessState = instance.Process,
                NewProcessState = workflowResult.Instance.Process,
                Events = [],
            },
            WorkflowParked = workflowResult.Parked,
        };

        activity?.SetProcessChangeResult(changeResult);
        return changeResult;
    }

    private async Task<ProcessChangeResult> ProcessNext(
        ProcessNextRequest request,
        CancellationToken cancellationToken = default
    )
    {
        using Activity? activity = _telemetry?.StartProcessNextActivity(request.Instance, request.Action);

        Instance instance = request.Instance;
        StorageVersionMetadata versions = request.InstanceVersions;

        if (
            !TryGetCurrentTaskIdAndAltinnTaskType(
                instance,
                out CurrentTaskIdAndAltinnTaskType? currentTaskIdAndAltinnTaskType,
                out ProcessChangeResult? invalidProcessStateError
            )
        )
        {
            activity?.SetProcessChangeResult(invalidProcessStateError);
            return invalidProcessStateError;
        }

        (string currentTaskId, string altinnTaskType) = currentTaskIdAndAltinnTaskType;

        bool authorized = await _processEngineAuthorizer.AuthorizeProcessNext(
            instance,
            request.Action,
            cancellationToken
        );

        if (!authorized)
        {
            var result = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Unauthorized,
                ErrorMessage =
                    $"User is not authorized to perform process next. Task ID: {LogSanitizer.Sanitize(currentTaskId)}. Task type: {LogSanitizer.Sanitize(altinnTaskType)}. Action: {LogSanitizer.Sanitize(request.Action ?? "none")}.",
            };
            activity?.SetProcessChangeResult(result);
            return result;
        }

        _logger.LogDebug(
            "User successfully authorized to perform process next. Task ID: {CurrentTaskId}. Task type: {AltinnTaskType}. Action: {ProcessNextAction}.",
            LogSanitizer.Sanitize(currentTaskId),
            LogSanitizer.Sanitize(altinnTaskType),
            LogSanitizer.Sanitize(request.Action ?? "none")
        );

        string checkedAction = request.Action ?? ConvertTaskTypeToAction(altinnTaskType);
        bool isServiceTask = CheckIfServiceTask(altinnTaskType) is not null;
        string? processNextAction = request.Action;
        bool abandonsTask = AbandonsTask(processNextAction);

        // A reject abandons the task; it is only honored when the bpmn allows it for this task.
        bool rejectAllowedForTask = abandonsTask && _processReader.IsActionAllowedForTask(currentTaskId, checkedAction);

        // Collection dependencies fence earlier workflows; checking them here would race the enqueue.
        // Only the process status refuses up front, and the task's workflow says whether to wait or resume.
        ProcessStatus? blockingProcessStatus = ProcessStatusHelper.GetBlockingStatus(instance);
        if (blockingProcessStatus is not null)
        {
            ProcessChangeResult blockedResult = await CreateProcessStatusBlockedResult(
                instance,
                blockingProcessStatus.Value,
                cancellationToken
            );
            activity?.SetProcessChangeResult(blockedResult);
            return blockedResult;
        }

        // An idle instance in a service task has no workflow for it. Unless a reject abandons the task, process/next
        // starts the task again. See WorkflowTaskStatus.ServiceTaskWithoutWorkflow.
        bool restartServiceTask = isServiceTask && !rejectAllowedForTask;
        if (
            restartServiceTask
            && await CheckServiceTaskRestart(instance, altinnTaskType, request.Action, cancellationToken) is { } refused
        )
        {
            activity?.SetProcessChangeResult(refused);
            return refused;
        }

        // The request's unit of work, as the user: the action stages its writes in it, the task's form data is made
        // final in it, and the transition prepares what it then holds in Storage. Nothing anyone sees changes until
        // the acquire commits it.
        InstanceDataUnitOfWork data = await _instanceDataUnitOfWorkInitializer.Init(
            instance,
            versions,
            currentTaskId,
            request.Language
        );
        // A task that signs its own form data is signed by submitting it: the sign action checks the signer and defers
        // the sign to this request, which prepares it with the task's final form data.
        var signAndSubmit = new SignAndSubmitDeferral();
        if (!abandonsTask && !restartServiceTask)
        {
            if (request.Action is not null)
            {
                UserActionResult userActionResult = await HandleUserAction(
                    data,
                    request,
                    signAndSubmit,
                    cancellationToken
                );

                if (userActionResult.ResultType is ResultType.Failure)
                {
                    var result = new ProcessChangeResult()
                    {
                        Success = false,
                        ErrorMessage = $"Action handler for action {LogSanitizer.Sanitize(request.Action)} failed!",
                        ErrorType = userActionResult.ErrorType,
                    };
                    activity?.SetProcessChangeResult(result);
                    return result;
                }

                if (data.StorageVersions != versions)
                {
                    instance = data.Instance;
                    versions = data.StorageVersions;
                    if (
                        !TryGetCurrentTaskIdAndAltinnTaskType(
                            instance,
                            out CurrentTaskIdAndAltinnTaskType? refreshedTask,
                            out ProcessChangeResult? refreshedProcessStateError
                        )
                    )
                    {
                        activity?.SetProcessChangeResult(refreshedProcessStateError);
                        return refreshedProcessStateError;
                    }

                    (currentTaskId, altinnTaskType) = refreshedTask;
                    isServiceTask = CheckIfServiceTask(altinnTaskType) is not null;
                }
            }
        }

        bool validate = !rejectAllowedForTask && !isServiceTask;
        if (rejectAllowedForTask)
        {
            _logger.LogInformation(
                "Skipping validation during process next because the action is 'reject' and the task is being abandoned."
            );
        }
        else if (isServiceTask)
        {
            _logger.LogInformation("Skipping validation during process next because the task is a service task.");
        }

        // A transition that ends the task makes its form data final here, as the user, and not in the workflow.
        bool endsTask = !restartServiceTask && !abandonsTask;
        ServiceResult<PreparedTransition, ProcessChangeResult> preparation = await PrepareTransition(
            data,
            currentTaskId,
            request.Language,
            endsTask,
            validate,
            signAndSubmit.Signature?.ToSignRequest(),
            cancellationToken
        );
        if (!preparation.Success)
        {
            activity?.SetProcessChangeResult(preparation.Error);
            return preparation.Error;
        }

        PreparedTransition prepared = preparation.Ok;

        // The authorized action is complete; gateways now read data as ServiceOwner, as the user has it.
        InstanceDataUnitOfWork transitionData = await DiscardPreparedOnFailure(
            prepared,
            async () =>
                prepared.UserView.CopyWith(
                    StorageAuthenticationMethod.ServiceOwner(),
                    await _authenticationContext.Current.GetLanguage(request.Language)
                )
        );
        ProcessStateChange processStateChange;
        IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>> signedFormData;
        try
        {
            processStateChange = await DiscardPreparedOnFailure(
                prepared,
                async () =>
                    restartServiceTask
                        ? CreateTaskRestart(instance)
                        : await ComputeNextTransition(transitionData, processNextAction)
            );
            // The receipt attaches the signed form data as committed, taken now, since the chain can delete it.
            SignatureContext? signature = signAndSubmit.AfterSubmit is null ? null : signAndSubmit.Signature;
            signedFormData = signature is null
                ? ImmutableDictionary<Guid, ReadOnlyMemory<byte>>.Empty
                : await DiscardPreparedOnFailure(
                    prepared,
                    () =>
                        prepared.UserView.GetCommittedFormData(
                            signature.DataElementSignatures.Select(signed => new DataElementIdentifier(
                                signed.DataElementId
                            ))
                        )
                );
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                exception,
                "Could not prepare the process transition from task {CurrentTaskId}. Action: {ProcessNextAction}.",
                LogSanitizer.Sanitize(currentTaskId),
                LogSanitizer.Sanitize(processNextAction ?? "none")
            );
            var transitionFailedResult = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Internal,
                ErrorTitle = "The process could not move on from the current task.",
                ErrorMessage = "Could not prepare the next process transition.",
            };
            activity?.SetProcessChangeResult(transitionFailedResult);
            return transitionFailedResult;
        }

        ProcessNextWorkflowResult workflowResult = await HandleMoveToNext(
            prepared,
            processNextAction,
            processStateChange,
            request.Language,
            cancellationToken
        );

        if (workflowResult.Failure?.WorkflowFailure.Kind == WorkflowFailureKind.DependencyFailed)
        {
            ProcessChangeResult blockedResult = CreateCurrentTaskWorkflowBlockedResult(ProcessNextState.ResumeRequired);
            activity?.SetProcessChangeResult(blockedResult);
            return blockedResult;
        }

        if (workflowResult.Failure is { } failure)
        {
            var failureResult = new ProcessChangeResult(workflowResult.Instance, workflowResult.InstanceVersions)
            {
                Success = false,
                ErrorType = ProcessErrorType.Internal,
                ErrorTitle = "Something went wrong while moving to the next task.",
                ErrorMessage = CreateWorkflowFailureMessage(failure.WorkflowFailure),
                WorkflowFailure = failure.WorkflowFailure,
                ProcessStateOnFailure = failure.ProcessStateCommitted ? workflowResult.Instance.Process : null,
            };
            activity?.SetProcessChangeResult(failureResult);
            return failureResult;
        }

        // A superseded acquire succeeds without moving the process; check task identity as well.
        ProcessState? newProcessState = workflowResult.Instance.Process;
        // An abandoned acquire commits nothing, so the instance is still at the versions the request read.
        if (!HasAdvanced(instance.Process, newProcessState) && workflowResult.InstanceVersions == versions)
        {
            var abandonedResult = new ProcessChangeResult(workflowResult.Instance, workflowResult.InstanceVersions)
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorTitle = "The process did not move on in time.",
                ErrorMessage =
                    "The transition was not committed in time, so nothing changed and the process did not move on. Try again.",
                ProcessNextState = ProcessNextState.Abandoned,
            };
            activity?.SetProcessChangeResult(abandonedResult);
            return abandonedResult;
        }

        if (!HasAdvanced(instance.Process, newProcessState))
        {
            ProcessChangeResult instanceChangedResult = CreateInstanceChangedResult(
                workflowResult.Instance,
                workflowResult.InstanceVersions
            );
            activity?.SetProcessChangeResult(instanceChangedResult);
            return instanceChangedResult;
        }

        if (signAndSubmit.AfterSubmit is { } afterSubmit)
        {
            // The process has moved on with the sign, so a failure here is logged, not answered.
            try
            {
                await afterSubmit(signedFormData, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(
                    exception,
                    "The sign action failed after the process moved on with its sign. Task ID: {CurrentTaskId}.",
                    LogSanitizer.Sanitize(currentTaskId)
                );
            }
        }

        var changeResult = new ProcessChangeResult(workflowResult.Instance, workflowResult.InstanceVersions)
        {
            Success = true,
            ProcessStateChange = new ProcessStateChange
            {
                OldProcessState = instance.Process,
                NewProcessState = newProcessState,
            },
            WorkflowParked = workflowResult.Parked,
        };

        activity?.SetProcessChangeResult(changeResult);
        return changeResult;
    }

    /// <summary>
    /// Why process/next does not start a service task without workflow again, or null when it does: an action the
    /// task does not take, refused as v8 refused it, a task the process no longer declares as a service task, or a
    /// workflow that still runs or must be resumed.
    /// </summary>
    private async Task<ProcessChangeResult?> CheckServiceTaskRestart(
        Instance instance,
        string altinnTaskType,
        string? action,
        CancellationToken cancellationToken
    )
    {
        if (action is not (null or "write") && action != altinnTaskType)
        {
            return new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorTitle = "User action not supported.",
                ErrorMessage =
                    $"Service tasks do not support running user actions. Received action {LogSanitizer.Sanitize(action)}.",
            };
        }

        // The restart runs the task type stored on the instance. A deploy that removed the task, or made it another
        // kind of element, would have it run for an element the process cannot move on from.
        string? taskId = instance.Process?.CurrentTask?.ElementId;
        if (_processReader.GetFlowElement(taskId) is not ServiceTask)
        {
            return new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorTitle = "Service task not in the process.",
                ErrorMessage =
                    $"The process no longer declares {LogSanitizer.Sanitize(taskId)} as a service task, so it cannot "
                    + "run again.",
            };
        }

        WorkflowTaskStatus workflowStatus = await _workflowEngineService.ResolveWorkflowTaskStatus(
            instance,
            cancellationToken
        );
        if (workflowStatus.ServiceTaskWithoutWorkflow)
        {
            return null;
        }

        // An idle instance in a service task never reads as idle: without a workflow it is ServiceTaskWithoutWorkflow.
        return CreateWorkflowBlockedResult(workflowStatus)
            ?? throw new UnreachableException("An idle instance in a service task read as idle.");
    }

    /// <summary>
    /// A transition from the current task to a new visit of it, which starts the task again without ending it.
    /// </summary>
    private static ProcessStateChange CreateTaskRestart(Instance instance)
    {
        ProcessState process = instance.Process ?? throw new ProcessException("Process is null");
        ProcessElementInfo task = process.CurrentTask ?? throw new ProcessException("Current task is null");
        ProcessState newProcessState = new()
        {
            Started = process.Started,
            StartEvent = process.StartEvent,
            CurrentTask = new ProcessElementInfo
            {
                Flow = (task.Flow ?? 0) + 1,
                ElementId = task.ElementId,
                Name = task.Name,
                AltinnTaskType = task.AltinnTaskType,
                FlowType = task.FlowType,
            },
        };
        return new ProcessStateChange
        {
            OldProcessState = new ProcessState
            {
                Started = process.Started,
                CurrentTask = task,
                StartEvent = process.StartEvent,
            },
            NewProcessState = newProcessState,
            Events = [CreateInstanceEvent(InstanceEventType.process_StartTask.ToString(), instance, newProcessState)],
        };
    }

    // Flow distinguishes a new visit when a gateway returns to the same task.
    private static bool HasAdvanced(ProcessState? oldProcessState, ProcessState? newProcessState)
    {
        ProcessElementInfo? oldTask = oldProcessState?.CurrentTask is { ElementId.Length: > 0 } oldCurrentTask
            ? oldCurrentTask
            : null;
        ProcessElementInfo? newTask = newProcessState?.CurrentTask is { ElementId.Length: > 0 } newCurrentTask
            ? newCurrentTask
            : null;
        return oldTask?.ElementId != newTask?.ElementId || (oldTask?.Flow ?? 0) != (newTask?.Flow ?? 0);
    }

    /// <summary>
    /// Makes the ending task's form data final in <paramref name="data"/>, and prepares what it then holds in Storage. Validators see the form data as the user has it, with what the prepare
    /// adds to the instance: the cleanup deletes hidden repeating-group rows, so an issue path into the final data
    /// would point at another row in the user's copy. A failed or throwing validation discards the prepared mutation.
    /// </summary>
    private async Task<ServiceResult<PreparedTransition, ProcessChangeResult>> PrepareTransition(
        InstanceDataUnitOfWork data,
        string currentTaskId,
        string? language,
        bool endsTask,
        bool validate,
        SignRequest? sign,
        CancellationToken cancellationToken
    )
    {
        Dictionary<Guid, ReadOnlyMemory<byte>> userFormData = data.GetChangedFormData();
        if (endsTask)
        {
            await _taskFormDataFinalizer.Finalize(data, currentTaskId);
        }

        PreparedInstanceMutation? preparedMutation;
        InstanceDataUnitOfWork userView;
        try
        {
            (preparedMutation, userView) = await data.Prepare(userFormData, sign, cancellationToken);
        }
        catch (Exception exception) when (StorageInstanceMoved.Is(exception))
        {
            return CreateInstanceChangedResult(current: null, StorageVersionMetadata.Empty);
        }
        catch (PlatformHttpException exception) when (exception.StatusCode == HttpStatusCode.Forbidden)
        {
            return new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Unauthorized,
                ErrorMessage = "Storage refused the changes of the transition for this user.",
            };
        }

        var prepared = new PreparedTransition(userView, data, preparedMutation?.Id, RequestFinalizedTask: endsTask);
        if (
            validate
            && await DiscardPreparedOnFailure(
                prepared,
                () => GetValidationError(prepared.UserView, currentTaskId, language)
            )
                is { } validationError
        )
        {
            await DiscardPrepared(prepared);
            return validationError;
        }

        return prepared;
    }

    /// <summary>
    /// Runs a step of the request between the prepare and the enqueue of the acquire, which then owns the prepared
    /// mutation, and discards the prepared mutation when the step throws.
    /// </summary>
    private async Task<T> DiscardPreparedOnFailure<T>(PreparedTransition prepared, Func<Task<T>> step)
    {
        try
        {
            return await step();
        }
        catch
        {
            await DiscardPrepared(prepared);
            throw;
        }
    }

    /// <summary>
    /// Discards what the request prepared but will not submit. Storage expires it anyway, so a failure is logged, not
    /// answered.
    /// </summary>
    private async Task DiscardPrepared(PreparedTransition prepared)
    {
        if (prepared.PreparedMutationId is not { } preparedMutationId)
        {
            return;
        }

        try
        {
            await prepared.Committed.DiscardPrepared(preparedMutationId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "Could not discard the prepared mutation {PreparedMutationId}. Storage expires it.",
                preparedMutationId
            );
        }
    }

    /// <summary>
    /// A transition the request prepared.
    /// </summary>
    /// <param name="UserView">The instance with the form data as the user has it, and what the prepare adds.</param>
    /// <param name="Committed">The instance and its data as the acquire commits them.</param>
    /// <param name="PreparedMutationId">The mutation the request prepared in Storage, or null when it had no changes.</param>
    /// <param name="RequestFinalizedTask">Whether the request made the ending task's form data final.</param>
    private sealed record PreparedTransition(
        InstanceDataUnitOfWork UserView,
        InstanceDataUnitOfWork Committed,
        Guid? PreparedMutationId,
        bool RequestFinalizedTask
    );

    private async Task<ProcessChangeResult?> GetValidationError(
        InstanceDataUnitOfWork dataAccessor,
        string currentTaskId,
        string? language
    )
    {
        List<ValidationIssueWithSource> validationIssues = await _validationService.ValidateInstanceAtTask(
            dataAccessor,
            currentTaskId,
            ignoredValidators: null,
            onlyIncrementalValidators: null,
            language: language
        );

        int errorCount = validationIssues.Count(v => v.Severity == ValidationIssueSeverity.Error);
        if (errorCount == 0)
        {
            return null;
        }

        return new ProcessChangeResult
        {
            Success = false,
            ErrorType = ProcessErrorType.Conflict,
            ErrorTitle = "Validation failed for task",
            ErrorMessage = $"{errorCount} validation errors found for task {currentTaskId}",
            ValidationIssues = validationIssues,
        };
    }

    /// <summary>
    /// Runs the action on <paramref name="cachedDataMutator"/>, which keeps its writes for the transition to prepare.
    /// A sign action defers a sign of the task's own form data to <paramref name="signAndSubmit"/>.
    /// </summary>
    private async Task<UserActionResult> HandleUserAction(
        InstanceDataUnitOfWork cachedDataMutator,
        ProcessNextRequest request,
        SignAndSubmitDeferral signAndSubmit,
        CancellationToken cancellationToken
    )
    {
        using var activity = _telemetry?.StartProcessHandleUserActionActivity(
            cachedDataMutator.Instance,
            request.Action
        );

        Authenticated currentAuth = _authenticationContext.Current;
        IUserAction? actionHandler = _userActionService.GetActionHandler(request.Action);

        if (actionHandler is null)
            return UserActionResult.SuccessResult();

        int? userId = currentAuth switch
        {
            Authenticated.User auth => auth.UserId,
            _ => null,
        };

        UserActionResult actionResult = await actionHandler.HandleAction(
            new UserActionContext(
                cachedDataMutator,
                userId,
                language: request.Language,
                authentication: currentAuth,
                onBehalfOf: request.ActionOnBehalfOf,
                cancellationToken: cancellationToken
            )
            {
                SignAndSubmit = signAndSubmit,
            }
        );

        if (actionResult.ResultType == ResultType.Failure)
        {
            return actionResult;
        }

        if (cachedDataMutator.HasAbandonIssues)
        {
            throw new InvalidOperationException(
                "Abandon issues found in data elements. Abandon issues should be handled by the action handler."
            );
        }

        // An action can also write to Storage through the clients, as the sign and payment actions do. The transition
        // is prepared at the versions Storage has after it.
        InstanceWithStorageMetadata current = await _instanceClient.GetInstanceWithStorageMetadata(
            cachedDataMutator.Instance,
            authenticationMethod: null,
            cancellationToken
        );
        if (current.Metadata != cachedDataMutator.StorageVersions)
        {
            cachedDataMutator.AdoptStorageState(current);
        }

        return actionResult;
    }

    /// <summary>
    /// Does not save process. Instance object is updated.
    /// </summary>
    private async Task<ProcessStateChange?> ProcessStart(Instance instance, string startEvent)
    {
        if (instance.Process != null)
        {
            return null;
        }

        DateTime now = DateTime.UtcNow;
        ProcessState startState = new()
        {
            Started = now,
            StartEvent = startEvent,
            CurrentTask = new ProcessElementInfo { Flow = 1, ElementId = startEvent },
        };

        instance.Process = startState;

        PlatformUser user = await ExtractPlatformUser();
        List<InstanceEvent> events =
        [
            CreateInstanceEvent(InstanceEventType.process_StartEvent.ToString(), instance, startState, user, now),
        ];

        // ! TODO: should probably improve nullability handling in the next major version
        return new ProcessStateChange
        {
            OldProcessState = null!,
            NewProcessState = startState,
            Events = events,
        };
    }

    private async Task<ProcessStateChange?> MoveProcessStateToNextAndGenerateEvents(
        IInstanceDataAccessor dataAccessor,
        string? action = null
    )
    {
        Instance instance = dataAccessor.Instance;
        if (instance.Process == null)
        {
            return null;
        }

        PlatformUser user = await ExtractPlatformUser();
        ProcessStateChange result = await ComputeNextTransition(dataAccessor, action);
        ApplyExecutionContext(result, user, DateTime.UtcNow);

        instance.Process = result.NewProcessState;

        return result;
    }

    private async Task<ProcessStateChange> ComputeNextTransition(IInstanceDataAccessor dataAccessor, string? action)
    {
        Instance instance = dataAccessor.Instance;
        ProcessState process = instance.Process ?? throw new ProcessException("Process is null");
        string currentTaskId =
            process.CurrentTask?.ElementId ?? throw new ProcessException("Current task element ID is null");
        ProcessElement nextElement =
            await _processNavigator.GetNextTask(dataAccessor, currentTaskId, action)
            ?? throw new ProcessException("Next process element was unexpectedly null");
        using var activity = _telemetry?.StartProcessGenerateChangeEventActivity(instance, GetLeaveEventType(action));

        var events = new List<InstanceEvent>();
        ProcessState oldProcessState = new()
        {
            Started = process.Started,
            CurrentTask = process.CurrentTask,
            StartEvent = process.StartEvent,
        };
        if (_processReader.IsProcessTask(currentTaskId))
        {
            events.Add(CreateInstanceEvent(GetLeaveEventType(action), instance, oldProcessState));
        }

        ProcessState newProcessState = new() { Started = process.Started, StartEvent = process.StartEvent };
        string nextElementId = nextElement.Id;
        if (_processReader.IsEndEvent(nextElementId))
        {
            using var endActivity = _telemetry?.StartProcessEndActivity(instance);
            newProcessState.EndEvent = nextElementId;
            events.Add(CreateInstanceEvent(InstanceEventType.process_EndEvent.ToString(), instance, newProcessState));
            // Submit event (to support Altinn2 SBL)
            events.Add(CreateInstanceEvent(InstanceEventType.Submited.ToString(), instance, newProcessState));
        }
        else if (_processReader.IsProcessTask(nextElementId))
        {
            var task = nextElement as ProcessTask;
            newProcessState.CurrentTask = new ProcessElementInfo
            {
                // A gateway loop back to the same task still creates a new task visit.
                Flow = (process.CurrentTask?.Flow ?? 0) + 1,
                ElementId = nextElementId,
                Name = nextElement.Name,
                AltinnTaskType = task?.ExtensionElements?.TaskExtension?.TaskType,
                FlowType = AbandonsTask(action)
                    ? ProcessSequenceFlowType.AbandonCurrentMoveToNext.ToString()
                    : ProcessSequenceFlowType.CompleteCurrentMoveToNext.ToString(),
            };
            events.Add(CreateInstanceEvent(InstanceEventType.process_StartTask.ToString(), instance, newProcessState));
        }
        else
        {
            throw new ProcessException($"The next process element {nextElementId} is neither a task nor an end event.");
        }

        return new ProcessStateChange
        {
            OldProcessState = oldProcessState,
            NewProcessState = newProcessState,
            Events = events,
        };
    }

    private static string GetLeaveEventType(string? action) =>
        AbandonsTask(action)
            ? InstanceEventType.process_AbandonTask.ToString()
            : InstanceEventType.process_EndTask.ToString();

    /// <summary>
    /// Whether process/next with <paramref name="action"/> abandons the task rather than end it.
    /// </summary>
    private static bool AbandonsTask(string? action) => action is "reject";

    /// <summary>
    /// The answer when the instance changed after the request read it, with the instance as Storage has it now when
    /// the request knows it.
    /// </summary>
    private static ProcessChangeResult CreateInstanceChangedResult(
        Instance? current,
        StorageVersionMetadata currentVersions
    ) =>
        new()
        {
            Success = false,
            ErrorType = ProcessErrorType.Conflict,
            ErrorTitle = "The instance changed before the transition started.",
            ErrorMessage =
                "The instance changed after this request read it, so the process did not move on. Refresh the instance and try again.",
            ProcessNextState = ProcessNextState.InstanceChanged,
            MutatedInstance = current,
            MutatedInstanceVersions = currentVersions,
        };

    private static InstanceEvent CreateInstanceEvent(
        string eventType,
        Instance instance,
        ProcessState processInfo,
        PlatformUser? user = null,
        DateTime? now = null
    ) =>
        new()
        {
            InstanceId = instance.Id,
            InstanceOwnerPartyId = instance.InstanceOwner.PartyId,
            EventType = eventType,
            Created = now,
            User = user,
            ProcessInfo = processInfo,
        };

    /// <summary>
    /// Applies the durable callback actor and time to a prepared transition without changing its historical state.
    /// </summary>
    internal static void ApplyExecutionContext(
        ProcessStateChange transition,
        Actor actor,
        DateTimeOffset executionReferenceTime
    ) => ApplyExecutionContext(transition, CreatePlatformUser(actor), executionReferenceTime.UtcDateTime);

    private static void ApplyExecutionContext(ProcessStateChange transition, PlatformUser user, DateTime now)
    {
        ProcessState newProcessState =
            transition.NewProcessState ?? throw new ProcessException("New process state is null");
        if (newProcessState.CurrentTask is { } newTask)
        {
            newTask.Started = now;
        }
        else if (newProcessState.EndEvent is not null)
        {
            newProcessState.Ended = now;
        }

        foreach (InstanceEvent instanceEvent in transition.Events ?? [])
        {
            instanceEvent.Created = now;
            instanceEvent.User = user;
            // Event snapshots are separate objects after serialization. Stamp the destination snapshots by event
            // type, so a loop to the same task never changes the source visit's timestamp.
            switch (instanceEvent.EventType)
            {
                case nameof(InstanceEventType.process_StartTask):
                    if (instanceEvent.ProcessInfo.CurrentTask is { } task)
                    {
                        task.Started = now;
                    }
                    break;
                case nameof(InstanceEventType.process_EndEvent):
                case nameof(InstanceEventType.Submited):
                    instanceEvent.ProcessInfo.Ended = now;
                    break;
            }
        }
    }

    private static PlatformUser CreatePlatformUser(Actor actor)
    {
        if (actor.UserId is int userId)
        {
            var platformUser = new PlatformUser
            {
                UserId = userId,
                NationalIdentityNumber = actor.NationalIdentityNumber,
            };
            if (actor.AuthenticationLevel is int authenticationLevel)
            {
                platformUser.AuthenticationLevel = authenticationLevel;
            }
            return platformUser;
        }

        if (actor.SystemUserId is Guid systemUserId)
        {
            var platformUser = new PlatformUser
            {
                SystemUserId = systemUserId,
                SystemUserOwnerOrgNo = actor.SystemUserOwnerOrgNo,
                SystemUserName = actor.SystemUserName,
            };
            if (actor.AuthenticationLevel is int authenticationLevel)
            {
                platformUser.AuthenticationLevel = authenticationLevel;
            }
            return platformUser;
        }

        var orgPlatformUser = new PlatformUser { OrgId = actor.OrgId };
        if (actor.AuthenticationLevel is int orgAuthenticationLevel)
        {
            orgPlatformUser.AuthenticationLevel = orgAuthenticationLevel;
        }
        return orgPlatformUser;
    }

    private async Task<PlatformUser> ExtractPlatformUser()
    {
        var currentAuth = _authenticationContext.Current;
        switch (currentAuth)
        {
            case Authenticated.User auth:
            {
                Authenticated.User.Details details;
                using (_telemetry?.StartProcessLoadAuthDetailsActivity(nameof(Authenticated.User)))
                {
                    details = await auth.LoadDetails(validateSelectedParty: true);
                }
                return new PlatformUser
                {
                    UserId = auth.UserId,
                    AuthenticationLevel = auth.AuthenticationLevel,
                    NationalIdentityNumber = details.Profile.Party.SSN,
                };
            }
            case Authenticated.Org:
                return new PlatformUser { }; // TODO: what do we do here?
            case Authenticated.ServiceOwner auth:
                return new PlatformUser { OrgId = auth.Name, AuthenticationLevel = auth.AuthenticationLevel };
            case Authenticated.SystemUser auth:
                return new PlatformUser
                {
                    SystemUserId = auth.SystemUserId[0],
                    SystemUserOwnerOrgNo = auth.SystemUserOrgNr.Get(Models.OrganizationNumberFormat.Local),
                    SystemUserName = null, // TODO: will get this name later when a lookup API is implemented or the name is passed in token
                    AuthenticationLevel = auth.AuthenticationLevel,
                };
            default:
                throw new InvalidOperationException($"Unknown authentication context: {currentAuth.GetType().Name}");
        }
    }

    private async Task<ProcessNextWorkflowResult> HandleMoveToNext(
        PreparedTransition prepared,
        string? action,
        ProcessStateChange processStateChange,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        InstanceDataUnitOfWork committed = prepared.Committed;
        using var activity = _telemetry?.StartProcessMoveToNextActivity(committed.Instance, action);

        // The workflow goes on from the data as the acquire commits it, at the versions the acquire expects.
        string state = await DiscardPreparedOnFailure(
            prepared,
            () => _workflowCallbackStateService.CaptureState(committed)
        );

        // The deadline starts as the acquire is enqueued, so slow validation does not use it up.
        var commit = new TransitionCommit(
            prepared.PreparedMutationId is { } preparedMutationId
                ? new PreparedMutationCommit(
                    preparedMutationId,
                    _timeProvider.GetUtcNow() + ProcessingStatusAcquirer.CommitWindow
                )
                : null,
            prepared.RequestFinalizedTask
        );
        return await _workflowEngineService.EnqueueAndWaitForProcessNext(
            committed.Instance,
            committed.StorageVersions,
            state,
            processStateChange,
            commit,
            language,
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public async Task EnqueueProcessNext(
        IInstanceDataAccessor dataAccessor,
        Actor actor,
        Guid dependsOnWorkflowId,
        string collectionKey,
        string state,
        DateTimeOffset executionReferenceTime,
        string? action = null,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default
    )
    {
        Instance instance = dataAccessor.Instance;
        ProcessStateChange processStateChange = await ComputeNextTransition(dataAccessor, action);
        ApplyExecutionContext(processStateChange, actor, executionReferenceTime);

        // No request made the ending task's data final, so its task end does.
        await _workflowEngineService.EnqueueDependentProcessNext(
            instance,
            processStateChange,
            dependsOnWorkflowId,
            collectionKey,
            state,
            actor,
            requestFinalizedTask: false,
            idempotencyKey,
            cancellationToken
        );
    }

    /// <summary>
    /// Selects the action a task type implies when process/next names none, such as the implicit reject.
    /// </summary>
    /// <remarks>
    /// This differs from the authorization table: unmapped task types keep their name, so <c>payment</c> does not
    /// invoke the <c>pay</c> action handler.
    /// </remarks>
    internal static string ConvertTaskTypeToAction(string actionOrTaskType)
    {
        switch (actionOrTaskType)
        {
            case AltinnTaskTypes.Data:
            case AltinnTaskTypes.Feedback:
            case AltinnTaskTypes.Pdf:
            case AltinnTaskTypes.EFormidling:
            case AltinnTaskTypes.FiksArkiv:
                return "write";
            case AltinnTaskTypes.Confirmation:
                return "confirm";
            case AltinnTaskTypes.Signing:
                return "sign";
            default:
                // Not any known task type, so assume it is an action type
                return actionOrTaskType;
        }
    }

    private static bool TryGetCurrentTaskIdAndAltinnTaskType(
        Instance instance,
        [NotNullWhen(true)] out CurrentTaskIdAndAltinnTaskType? state,
        [NotNullWhen(false)] out ProcessChangeResult? error
    )
    {
        state = null; // allowed because the method may return false
        error = null;

        ProcessState? process = instance.Process;

        if (process is null)
        {
            error = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorMessage = "The instance is missing process information.",
            };
            return false;
        }

        if (process.Ended is not null)
        {
            error = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorMessage = "Process is ended.",
            };
            return false;
        }

        if (process.CurrentTask?.ElementId is not string taskId)
        {
            error = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorMessage = "Process is not started. Use start!",
            };
            return false;
        }

        if (process.CurrentTask.AltinnTaskType is not string taskType)
        {
            error = new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorMessage = "Instance does not have current altinn task type information!",
            };
            return false;
        }

        state = new CurrentTaskIdAndAltinnTaskType(taskId, taskType);
        return true;
    }

    private static string CreateWorkflowFailureMessage(WorkflowFailure workflowFailure) =>
        workflowFailure.Kind switch
        {
            WorkflowFailureKind.StepFailed => workflowFailure.LastError?.Message ?? "A workflow step failed.",
            WorkflowFailureKind.DependencyFailed => workflowFailure.LastError?.Message
                ?? "A workflow failed because a dependency failed.",
            WorkflowFailureKind.EngineFault => workflowFailure.LastError?.Message
                ?? "The workflow engine failed while moving to the next task.",
            WorkflowFailureKind.Timeout => "Timeout while waiting for workflows to complete.",
            _ => "Workflow execution failed.",
        };

    private static ProcessChangeResult CreateCurrentTaskWorkflowBlockedResult(ProcessNextState blockedState) =>
        blockedState switch
        {
            ProcessNextState.Retrying => new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorTitle = "Task is still being processed.",
                ErrorMessage =
                    "The current task is still being processed by the workflow engine. Wait for automatic retries to finish before trying again.",
                ProcessNextState = ProcessNextState.Retrying,
            },
            ProcessNextState.ResumeRequired => new ProcessChangeResult
            {
                Success = false,
                ErrorType = ProcessErrorType.Conflict,
                ErrorTitle = "Task must be resumed before it can continue.",
                ErrorMessage = "The current task has a failed workflow that must be resumed before it can continue.",
                ProcessNextState = ProcessNextState.ResumeRequired,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(blockedState), blockedState, null),
        };

    /// <summary>
    /// The answer to a request the current task's workflow blocks: retry while it runs, resume once it has failed. Null
    /// when the status is idle.
    /// </summary>
    private static ProcessChangeResult? CreateWorkflowBlockedResult(WorkflowTaskStatus workflowStatus) =>
        workflowStatus.Status switch
        {
            WorkflowActivityStatus.Processing => CreateCurrentTaskWorkflowBlockedResult(ProcessNextState.Retrying),
            WorkflowActivityStatus.Failed => CreateCurrentTaskWorkflowBlockedResult(ProcessNextState.ResumeRequired),
            _ => null,
        };

    private async Task<ProcessChangeResult> CreateProcessStatusBlockedResult(
        Instance instance,
        ProcessStatus currentStatus,
        CancellationToken cancellationToken
    )
    {
        WorkflowTaskStatus workflowStatus = await _workflowEngineService.ResolveWorkflowTaskStatus(
            instance,
            cancellationToken
        );
        if (CreateWorkflowBlockedResult(workflowStatus) is { } blockedResult)
        {
            return blockedResult;
        }

        // Idle: the transition finished after the read, or nothing owns the instance; only the status is certain.
        var problem = ProcessStatusHelper.CreateMutationProblem(currentStatus);
        return new ProcessChangeResult
        {
            Success = false,
            ErrorType = ProcessErrorType.Conflict,
            ErrorTitle = problem.Title,
            ErrorMessage = problem.Detail,
            BlockingProcessStatus = currentStatus,
        };
    }

    private IServiceTask? CheckIfServiceTask(string? altinnTaskType)
    {
        if (altinnTaskType is null)
            return null;

        return _appImplementationFactory.FindServiceTask(altinnTaskType);
    }

    private sealed record CurrentTaskIdAndAltinnTaskType(string CurrentTaskId, string AltinnTaskType);
}
