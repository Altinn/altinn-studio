using System.Globalization;
using System.Net;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// Result from <see cref="ProcessNextRequestFactory.CreateChainInitiating"/> containing both the request body
/// and the metadata that must be sent via URL path and HTTP headers.
/// </summary>
internal sealed record WorkflowEnqueueEnvelope(
    WorkflowEnqueueRequest Request,
    string Namespace,
    string IdempotencyKey,
    string? CollectionKey
);

/// <summary>
/// Factory for creating WorkflowEnqueueRequest objects from process state changes.
/// Maps instance events to steps and assembles the complete request.
/// </summary>
internal sealed class ProcessNextRequestFactory
{
    // The Studio admin panel groups an instance's workflows into transitions by the source task, source flow
    // and target task labels below, and attributes steps by the element label. AdminPanelLabelsTests fails
    // when one of them is renamed here without the panel's appWorkflowLabels.json.

    /// <summary>
    /// Element id of the task the transition left. Absent on initial task start.
    /// </summary>
    internal const string ProcessNextSourceTaskLabel = "processNextSourceTask";

    /// <summary>
    /// Invariant flow number of the task visit the transition left. Absent on initial task start.
    /// </summary>
    internal const string ProcessNextSourceFlowLabel = "processNextSourceFlow";

    /// <summary>
    /// Element id of the task the transition moves to. Absent on process end.
    /// </summary>
    internal const string ProcessNextTargetTaskLabel = "processNextTargetTask";

    /// <summary>
    /// The instance guid ("N" format), present on every process-next workflow. Groups all
    /// transitions of an instance for label-based lookups (mirrors the collection key).
    /// </summary>
    internal const string ProcessNextInstanceGuidLabel = "processNextInstanceGuid";

    /// <summary>
    /// <strong>Step</strong> label (the others here are workflow labels): the bare id of the BPMN element
    /// whose lifecycle this step runs — the task being left on a task-end/abandon step, the task being
    /// entered on a task-start step, and the end event on a process-end step. A transition's step list
    /// spans two elements, so the element is a per-step fact and cannot be read off the workflow's own
    /// labels; this is what lets a consumer attribute a step to an element without knowing what any
    /// command is called.
    ///
    /// Carried only by the task-end, abandon and task-start lifecycle steps, which are exactly the runs the
    /// dashboard brackets under one element name. The transition-level steps around them
    /// (<c>AcquireProcessingStatus</c>, <c>CommitProcessState</c>, <c>EnqueueAuxiliaryWorkflows</c>) belong
    /// to the transition rather than to either element and stay unlabeled, and so do the post-commit and
    /// auxiliary steps: labeling those would draw the entering element's name a second time, after the
    /// task start, around work the first bracket already named.
    /// </summary>
    internal const string ProcessNextElementLabel = "processNextElement";

    /// <summary>
    /// OperationId prefix for the transition's primary process-next workflow (the one the process waits on,
    /// carrying the task-end, commit, task-start and post-commit steps).
    /// </summary>
    internal const string PrimaryOperationIdPrefix = "Process next:";

    /// <summary>
    /// How long a step of the workflow that creates an instance is retried, so that a step that keeps failing fails
    /// the workflow while the request that creates the instance waits for it.
    /// </summary>
    internal static readonly TimeSpan InstantiationStepRetryDuration = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest one attempt of a step of the workflow that creates an instance may take.
    /// </summary>
    internal static readonly TimeSpan InstantiationStepMaxExecutionTime = TimeSpan.FromSeconds(20);

    /// <summary>
    /// OperationId prefix for the auxiliary workflows (one single-step workflow per auxiliary step,
    /// enqueued as an atomic batch after the task start by <see cref="EnqueueAuxiliaryWorkflows"/>; each
    /// OperationId carries the command key as a suffix). A human-readable naming convention for ops queries
    /// and logs only - identification (wait/settle scoping, failure classification) is by the workflow role
    /// the engine reports (see <see cref="WorkflowEngineService.IsAuxiliaryWorkflow"/>), not by this string.
    /// </summary>
    internal const string AuxiliaryOperationIdPrefix = "Process next auxiliary:";

    /// <summary>
    /// OperationId prefix for a receive workflow — enqueued by <see cref="ServiceTaskRelay"/>, never by this
    /// factory; the constant lives here beside its siblings. A display name: the waits tell these workflows by
    /// their steps, not by this string.
    /// </summary>
    internal const string MailboxReceiveOperationIdPrefix = "Mailbox receive:";

    /// <summary>
    /// OperationId prefix for the workflow of a service task's pipeline item after the first, followed by the task and
    /// the item's index — enqueued by <see cref="ServiceTaskRelay"/>, never by this factory. A display name, like the
    /// receive prefix above.
    /// </summary>
    internal const string ServiceTaskStageOperationIdPrefix = "Service task stage:";

    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IAuthenticationContext _authenticationContext;
    private readonly AppIdentifier _appIdentifier;
    private readonly AppSettings _appSettings;
    private readonly IWorkflowCallbackTokenGenerator _callbackTokenGenerator;
    private readonly ProcessStepOptionsResolver _stepOptionsResolver;
    private readonly WorkflowDataEncryptor _encryptor;
    private readonly IAppMetadata _appMetadata;

    public ProcessNextRequestFactory(
        AppImplementationFactory appImplementationFactory,
        IAuthenticationContext authenticationContext,
        AppIdentifier appIdentifier,
        IOptions<AppSettings> appSettings,
        IWorkflowCallbackTokenGenerator callbackTokenGenerator,
        ProcessStepOptionsResolver stepOptionsResolver,
        WorkflowDataEncryptor encryptor,
        IAppMetadata appMetadata
    )
    {
        _appImplementationFactory = appImplementationFactory;
        _authenticationContext = authenticationContext;
        _appIdentifier = appIdentifier;
        _appSettings = appSettings.Value;
        _callbackTokenGenerator = callbackTokenGenerator;
        _stepOptionsResolver = stepOptionsResolver;
        _encryptor = encryptor;
        _appMetadata = appMetadata;
    }

    /// <summary>
    /// Creates a WorkflowEnqueueEnvelope from the process state change.
    /// The bundle contains the request body plus the metadata (namespace, idempotency key,
    /// collection key) that must be sent via URL path and HTTP headers.
    /// <paramref name="language"/> is the language the instance was created with (see <see cref="ExtractActor"/>).
    /// </summary>
    public Task<WorkflowEnqueueEnvelope> CreateChainInitiating(
        Instance instance,
        ProcessStateChange processStateChange,
        string idempotencyKey,
        string? state = null,
        bool isInstantiation = false,
        Dictionary<string, string>? prefill = null,
        InstantiationNotification? notification = null,
        string? language = null
    ) =>
        Create(
            instance,
            processStateChange,
            acquireProcessingStatus: true,
            state,
            isInstantiation,
            actor: null,
            language,
            dependsOn: null,
            prefill,
            notification,
            idempotencyKey
        );

    /// <summary>
    /// Creates the acquire-only workflow for process/next.
    /// </summary>
    public async Task<WorkflowEnqueueEnvelope> CreateAcquire(
        Instance instance,
        ProcessStateChange processStateChange,
        string state,
        string idempotencyKey,
        string? language
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        InstanceIdentifier instanceId = new(instance);
        Actor actor = await ExtractActor(language);
        List<WorkflowRequest> workflows =
        [
            new WorkflowRequest
            {
                OperationId = $"{PrimaryOperationIdPrefix} Mark instance as processing",
                Steps =
                [
                    CreateStep(
                        instanceId.InstanceGuid,
                        ProcessingStatusAcquirer.Key,
                        new AcquireProcessingStatusPayload(processStateChange)
                    ),
                ],
                State = state,
            },
        ];
        var context = new AppWorkflowContext
        {
            Org = _appIdentifier.Org,
            App = _appIdentifier.App,
            InstanceOwnerPartyId = instanceId.InstanceOwnerPartyId,
            InstanceGuid = instanceId.InstanceGuid,
            CallbackToken = _callbackTokenGenerator.GenerateToken(instanceId.InstanceGuid, actor, workflows),
        };
        var request = new WorkflowEnqueueRequest
        {
            Labels = CreateProcessNextLabels(
                instanceId,
                instance.Process?.CurrentTask,
                processStateChange.NewProcessState?.CurrentTask?.ElementId
            ),
            Context = JsonSerializer.SerializeToElement(context),
            Workflows = workflows,
        };
        return new WorkflowEnqueueEnvelope(
            request,
            $"{_appIdentifier.Org}/{_appIdentifier.App}",
            idempotencyKey,
            CreateCollectionKey(instanceId)
        );
    }

    /// <summary>
    /// Creates an engine-owned continuation that remains inside an already acquired transition chain.
    /// </summary>
    public Task<WorkflowEnqueueEnvelope> CreateDependent(
        Instance instance,
        ProcessStateChange processStateChange,
        string state,
        Actor actor,
        IEnumerable<WorkflowRef> dependsOn,
        string idempotencyKey
    ) =>
        Create(
            instance,
            processStateChange,
            acquireProcessingStatus: false,
            state,
            isInstantiation: false,
            actor,
            language: null,
            dependsOn,
            prefill: null,
            notification: null,
            idempotencyKey
        );

    private async Task<WorkflowEnqueueEnvelope> Create(
        Instance instance,
        ProcessStateChange processStateChange,
        bool acquireProcessingStatus,
        string? state,
        bool isInstantiation,
        Actor? actor,
        string? language,
        IEnumerable<WorkflowRef>? dependsOn,
        Dictionary<string, string>? prefill,
        InstantiationNotification? notification,
        string idempotencyKey
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        InstanceIdentifier instanceId = new(instance);
        AssembledSteps assembled = AssembleSteps(
            instanceId.InstanceGuid,
            processStateChange,
            acquireProcessingStatus,
            isInstantiation,
            prefill,
            notification
        );
        string fromTaskId =
            processStateChange.OldProcessState?.CurrentTask?.ElementId
            ?? processStateChange.NewProcessState?.StartEvent
            ?? "Start event";
        string toTaskId =
            processStateChange.NewProcessState?.CurrentTask?.ElementId
            ?? processStateChange.NewProcessState?.EndEvent
            ?? "End event";

        Actor resolvedActor = actor ?? await ExtractActor(language);

        string ns = $"{_appIdentifier.Org}/{_appIdentifier.App}";
        string? collectionKey = CreateCollectionKey(instanceId);
        Dictionary<string, string> labels = CreateProcessNextLabels(
            instanceId,
            processStateChange.OldProcessState?.CurrentTask,
            processStateChange.NewProcessState?.CurrentTask?.ElementId
        );

        // One EnqueueAuxiliaryWorkflows step after the entered task's start schedules the transition's
        // auxiliary workflows, so they exist only once the transition has committed and the task started.
        List<StepRequest> auxiliary = [];
        if (assembled.Auxiliary.Count > 0)
        {
            var auxiliaryEnqueueRequest = new WorkflowEnqueueRequest
            {
                Labels = labels,
                // Runtime authentication is added by the enqueue command. Embedding a freshly minted
                // callback token here would change the parent's hashed payload on every reconstruction.
                // One workflow per independent outcome, so each gets its own failure containment - a
                // dead-lettered event registration must not starve the notification behind it - and its
                // own retry pacing, alert row, and redrive. Steps share a workflow only when a later one
                // follows up an earlier one, as the notification's delivery check follows its send.
                // Should one auxiliary workflow ever need ordering relative to another, express it
                // explicitly via DependsOn rather than as an accident of list position.
                Workflows = assembled
                    .Auxiliary.Select(workflowSteps => new WorkflowRequest
                    {
                        OperationId =
                            $"{AuxiliaryOperationIdPrefix} {fromTaskId} -> {toTaskId} · {workflowSteps[0].OperationId}",
                        Steps = workflowSteps,
                        // The command injects State (this step's commit-time state blob) and
                        // Links (the primary workflow id) when it executes.
                        // Auxiliary and started immediately: independent roots that neither consume
                        // nor become collection heads, so the ProcessNext wait and the next
                        // transition never key off them.
                        IsHead = false,
                        DependsOnHeads = false,
                    })
                    .ToList(),
            };
            auxiliary.Add(CreateEnqueueAuxiliaryWorkflowsStep(instanceId.InstanceGuid, auxiliaryEnqueueRequest));
        }

        // Auxiliary workflows announce a transition once it is complete. A task transition is complete
        // once the entered task has started, so they go before slow post-commit work such as a service
        // task. A process end is complete only after its post-commit steps release the instance, so they
        // wait for those.
        List<StepRequest> throughTaskStart = assembled.ThroughTaskStart;
        List<StepRequest> primaryPostCommit = assembled.PrimaryPostCommit;
        if (isInstantiation)
        {
            // A service task that is the first task runs in this workflow too, and keeps its own retries
            throughTaskStart = [.. throughTaskStart.Select(WithInstantiationLimits)];
            auxiliary = [.. auxiliary.Select(WithInstantiationLimits)];
            primaryPostCommit =
            [
                .. primaryPostCommit.Select(step => IsServiceTaskStep(step) ? step : WithInstantiationLimits(step)),
            ];
        }

        List<StepRequest> steps = assembled.EndsProcess
            ? [.. throughTaskStart, .. primaryPostCommit, .. auxiliary]
            : [.. throughTaskStart, .. auxiliary, .. primaryPostCommit];

        List<WorkflowRequest> workflows =
        [
            new WorkflowRequest
            {
                OperationId = $"{PrimaryOperationIdPrefix} {fromTaskId} -> {toTaskId}",
                Steps = steps,
                State = state,
                DependsOn = dependsOn,
            },
        ];
        var context = new AppWorkflowContext
        {
            Org = _appIdentifier.Org,
            App = _appIdentifier.App,
            InstanceOwnerPartyId = instanceId.InstanceOwnerPartyId,
            InstanceGuid = instanceId.InstanceGuid,
            CallbackToken = _callbackTokenGenerator.GenerateToken(instanceId.InstanceGuid, resolvedActor, workflows),
        };

        var request = new WorkflowEnqueueRequest
        {
            Labels = labels,
            Context = JsonSerializer.SerializeToElement(context),
            Workflows = workflows,
        };

        return new WorkflowEnqueueEnvelope(request, ns, idempotencyKey, collectionKey);
    }

    /// <summary>
    /// The collection key that groups every process-next workflow for an instance. This is the
    /// single source of truth for the key algorithm: any caller that needs to look up an instance's
    /// workflows (e.g. read-path status enrichment in <c>ResolveWorkflowTaskStatus</c>) must derive
    /// the key here, so a future change (e.g. adding a prefix) trickles down to enqueue and lookups
    /// alike and they cannot drift apart.
    /// </summary>
    internal static string CreateCollectionKey(InstanceIdentifier instanceIdentifier) =>
        $"{instanceIdentifier.InstanceGuid}";

    internal static Dictionary<string, string> CreateProcessNextLabels(
        InstanceIdentifier instanceId,
        ProcessElementInfo? sourceTask,
        string? targetTaskId
    )
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);

        if (sourceTask is { ElementId.Length: > 0 })
        {
            labels[ProcessNextSourceTaskLabel] = sourceTask.ElementId;
            labels[ProcessNextSourceFlowLabel] = (sourceTask.Flow ?? 0).ToString(CultureInfo.InvariantCulture);
        }

        if (targetTaskId is { Length: > 0 })
        {
            labels[ProcessNextTargetTaskLabel] = targetTaskId;
        }

        labels[ProcessNextInstanceGuidLabel] = instanceId.InstanceGuid.ToString("N", CultureInfo.InvariantCulture);
        return labels;
    }

    /// <summary>
    /// The assembled step lists for one transition: the primary workflow's sequence through the entered
    /// task's start (task end, the CommitProcessState commit, task start), the primary post-commit steps
    /// that follow it, and the auxiliary steps destined for the separate auxiliary workflows (enqueued after
    /// the task start by <see cref="EnqueueAuxiliaryWorkflows"/>).
    /// </summary>
    private readonly record struct AssembledSteps(
        List<StepRequest> ThroughTaskStart,
        List<StepRequest> PrimaryPostCommit,
        List<List<StepRequest>> Auxiliary,
        bool EndsProcess
    );

    private AssembledSteps AssembleSteps(
        Guid instanceGuid,
        ProcessStateChange processStateChange,
        bool acquireProcessingStatus,
        bool isInstantiation,
        Dictionary<string, string>? prefill = null,
        InstantiationNotification? notification = null
    )
    {
        var taskEndSteps = new List<StepRequest>();
        var taskStartSteps = new List<StepRequest>();
        var primaryPostCommitSteps = new List<StepRequest>();
        var auxiliaryWorkflows = new List<List<StepRequest>>();
        bool endsProcess = false;
        bool serviceTaskFollowsCommit = false;

        bool isInitialTaskStart = processStateChange.OldProcessState?.CurrentTask is null;

        foreach (InstanceEvent instanceEvent in processStateChange.Events ?? [])
        {
            if (!Enum.TryParse(instanceEvent.EventType, true, out InstanceEventType instanceEventType))
                continue;

            if (instanceEventType is InstanceEventType.process_EndEvent)
            {
                endsProcess = true;
            }

            string? altinnTaskType = instanceEvent.ProcessInfo?.CurrentTask?.AltinnTaskType;
            string? serviceTaskType = GetServiceTaskType(altinnTaskType);

            WorkflowStepSet? eventSteps = GetWorkflowStepsForInstanceEvent(
                instanceEvent,
                instanceEventType,
                altinnTaskType,
                serviceTaskType,
                isInitialTaskStart,
                isInstantiation,
                prefill,
                notification
            );
            if (eventSteps != null)
            {
                if (eventSteps.ServiceTaskFollowsCommit)
                {
                    serviceTaskFollowsCommit = true;
                }

                // The BPMN element these steps run for, which is the task for every event that has one
                // and the end event for process end — where CurrentTask is deliberately null, the ended
                // state having no current task.
                string? eventElementId =
                    instanceEvent.ProcessInfo?.CurrentTask?.ElementId ?? instanceEvent.ProcessInfo?.EndEvent;

                // Task-end/abandon steps go in the first group, task-start steps in the second.
                // CommitProcessState goes between them, so each group runs while Storage holds the task it
                // belongs to: Storage checks a data type's taskIds against the stored current task.
                if (instanceEventType is InstanceEventType.process_EndTask or InstanceEventType.process_AbandonTask)
                {
                    taskEndSteps.AddRange(
                        eventSteps
                            .LifecycleSteps.ToStepRequests(_stepOptionsResolver, _encryptor, instanceGuid)
                            .WithProcessElement(eventElementId)
                    );
                }
                else
                {
                    taskStartSteps.AddRange(
                        eventSteps
                            .LifecycleSteps.ToStepRequests(_stepOptionsResolver, _encryptor, instanceGuid)
                            .WithProcessElement(eventElementId)
                    );
                }

                primaryPostCommitSteps.AddRange(
                    eventSteps.PrimaryPostCommitSteps.ToStepRequests(_stepOptionsResolver, _encryptor, instanceGuid)
                );
                auxiliaryWorkflows.AddRange(
                    eventSteps.AuxiliaryWorkflows.Select(workflowSteps =>
                        workflowSteps.ToStepRequests(_stepOptionsResolver, _encryptor, instanceGuid).ToList()
                    )
                );
            }
        }

        var throughTaskStart = new List<StepRequest>();
        if (acquireProcessingStatus)
        {
            throughTaskStart.Add(CreateStep(instanceGuid, ProcessingStatusAcquirer.Key));
        }
        throughTaskStart.AddRange(taskEndSteps);
        throughTaskStart.Add(CreateCommitProcessStateStep(instanceGuid, processStateChange));
        throughTaskStart.AddRange(taskStartSteps);

        // The last step releases the instance, unless a service task follows: its continuation workflow
        // carries on the transition and releases when it finishes.
        if (!serviceTaskFollowsCommit)
        {
            primaryPostCommitSteps.Add(CreateStep(instanceGuid, ReleaseProcessingStatus.Key));
        }

        return new AssembledSteps(throughTaskStart, primaryPostCommitSteps, auxiliaryWorkflows, endsProcess);
    }

    private WorkflowStepSet? GetWorkflowStepsForInstanceEvent(
        InstanceEvent instanceEvent,
        InstanceEventType eventType,
        string? altinnTaskType,
        string? serviceTaskType,
        bool isInitialTaskStart,
        bool isInstantiation,
        Dictionary<string, string>? prefill,
        InstantiationNotification? notification
    )
    {
        switch (eventType)
        {
            case InstanceEventType.process_StartEvent:
                return null;
            case InstanceEventType.process_StartTask:
            {
                string taskId = GetRequiredEventTaskId(instanceEvent, eventType);
                return WorkflowStepSet.GetTaskStartSteps(
                    new TaskStartContext
                    {
                        StartPipeline = ResolveProcessTaskPipeline(altinnTaskType, LifecyclePhase.Start),
                        ServiceTask = ResolveServiceTask(serviceTaskType),
                        StartingHook = FindTaskHook<IOnTaskStartingHandler>(
                            taskId,
                            (hook, id) => hook.ShouldRunForTask(id)
                        ),
                        IsInitialTaskStart = isInitialTaskStart,
                        IsInstantiation = isInstantiation,
                        Prefill = isInitialTaskStart ? prefill : null,
                        Notification = isInitialTaskStart ? notification : null,
                        RegisterEvents = _appSettings.RegisterEventsWithEventsComponent,
                    }
                );
            }
            case InstanceEventType.process_EndTask:
            {
                string taskId = GetRequiredEventTaskId(instanceEvent, eventType);
                return WorkflowStepSet.GetTaskEndSteps(
                    ResolveProcessTaskPipeline(altinnTaskType, LifecyclePhase.End),
                    FindTaskHook<IOnTaskEndingHandler>(taskId, (hook, id) => hook.ShouldRunForTask(id))
                );
            }
            case InstanceEventType.process_AbandonTask:
                return WorkflowStepSet.GetTaskAbandonSteps(
                    ResolveProcessTaskPipeline(altinnTaskType, LifecyclePhase.Abandon),
                    FindTaskHook<IOnTaskAbandoningHandler>(
                        GetRequiredEventTaskId(instanceEvent, eventType),
                        (hook, id) => hook.ShouldRunForTask(id)
                    )
                );
            case InstanceEventType.process_EndEvent:
                return WorkflowStepSet.GetProcessEndSteps(
                    new ProcessEndContext
                    {
                        ProcessEndedHook = HandlerForStepOptions(
                            _appImplementationFactory.GetAll<IOnProcessEndedHandler>()
                        ),
                        RegisterEvents = _appSettings.RegisterEventsWithEventsComponent,
                        ConfirmComplete = _appMetadata.ApplicationMetadata.OnProcessEnd?.Confirm is true,
                    }
                );
            default:
                return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="altinnTaskType"/> names a service task the app registers.
    /// </summary>
    internal bool IsServiceTask(string? altinnTaskType) => GetServiceTaskType(altinnTaskType) is not null;

    private string? GetServiceTaskType(string? altinnTaskType)
    {
        if (altinnTaskType is null)
            return null;

        return _appImplementationFactory.FindServiceTask(altinnTaskType) is not null ? altinnTaskType : null;
    }

    /// <summary>
    /// The service task and its composed pipeline, or null when this is not a service task (or names a
    /// type no implementation is registered for). Read at enqueue time: this is the moment the pipeline's
    /// shape is fixed for the transition's workflow — callback dispatch is by item index.
    /// </summary>
    private ResolvedServiceTask? ResolveServiceTask(string? serviceTaskType) =>
        serviceTaskType is not null
        && _appImplementationFactory.FindServiceTask(serviceTaskType)?.ResolvePipeline() is { } pipeline
            ? new ResolvedServiceTask(serviceTaskType, pipeline)
            : null;

    /// <summary>
    /// The lifecycle pipeline the task type composes for <paramref name="phase"/>, resolved the same way the
    /// step resolves it when it runs. Read at enqueue time to plan one step per stage. A type with no registered
    /// implementation (startup validation rejects that) gets a single step, which reports the missing
    /// implementation when it runs.
    /// </summary>
    private ProcessTaskPipeline ResolveProcessTaskPipeline(string? altinnTaskType, LifecyclePhase phase) =>
        new ProcessTaskResolver(_appImplementationFactory).FindProcessTaskInstance(altinnTaskType) is { } task
            ? task.ResolvePipeline(phase)
            : _unresolvedTaskPipeline;

    private static readonly ProcessTaskPipeline _unresolvedTaskPipeline = new PipelineBuilder.Lifecycle()
        .Stage(_ => Task.FromResult(StageResult.Completed()))
        .ToPipeline();

    /// <summary>
    /// The <typeparamref name="THandler"/> the task's hook step takes its options from, or null when none runs for
    /// the task and no step is planned. The step runs against the same task id, so it runs the handlers this chose
    /// among.
    /// </summary>
    private THandler? FindTaskHook<THandler>(string taskId, Func<THandler, string, bool> runsForTask)
        where THandler : class =>
        HandlerForStepOptions(
            _appImplementationFactory.GetAll<THandler>().Where(handler => runsForTask(handler, taskId))
        );

    /// <summary>
    /// The handler whose step options the hook step carries: the first that declares any, since the one step runs
    /// all of them, or else the first. Null when there is none.
    /// </summary>
    private static THandler? HandlerForStepOptions<THandler>(IEnumerable<THandler> handlers)
        where THandler : class
    {
        List<THandler> all = handlers.ToList();
        return all.FirstOrDefault(handler => handler is IProcessStepConfigurable { StepOptions: not null })
            ?? all.FirstOrDefault();
    }

    private static string GetRequiredEventTaskId(InstanceEvent instanceEvent, InstanceEventType eventType) =>
        instanceEvent.ProcessInfo?.CurrentTask?.ElementId
        ?? throw new InvalidOperationException($"Workflow event {eventType} is missing current task information.");

    /// <summary>
    /// The actor the chain's callbacks run on behalf of, from the current request's authentication.
    /// </summary>
    /// <param name="language">
    /// The language the caller chose in the app, sent with process/next or instantiation, or null when the request
    /// has none. Every callback of the chain restores its data mutator in the actor's language, so the caller's
    /// profile language (nb for anyone but a user) is only the fallback. Like the rest of the actor it
    /// rides in the callback token, in the context that the engine leaves out of its idempotency hash.
    /// </param>
    private async Task<Actor> ExtractActor(string? language)
    {
        Authenticated currentAuth = _authenticationContext.Current;
        if (currentAuth is Authenticated.User user)
        {
            Authenticated.User.Details details = await user.LoadDetails(validateSelectedParty: true);
            return new Actor
            {
                UserId = user.UserId,
                AuthenticationLevel = user.AuthenticationLevel,
                NationalIdentityNumber = details.Profile.Party.SSN,
                Language = await currentAuth.GetLanguage(language),
            };
        }

        string resolvedLanguage = await currentAuth.GetLanguage(language);
        return currentAuth switch
        {
            Authenticated.Org => throw new ServiceException(
                HttpStatusCode.Forbidden,
                "An organization that is not a service owner cannot create instances or move the process. Use a system user."
            ),
            Authenticated.ServiceOwner serviceOwner => new Actor
            {
                OrgId = serviceOwner.Name,
                AuthenticationLevel = serviceOwner.AuthenticationLevel,
                Language = resolvedLanguage,
            },
            Authenticated.SystemUser systemUser => new Actor
            {
                AuthenticationLevel = systemUser.AuthenticationLevel,
                SystemUserId = systemUser.SystemUserId[0],
                SystemUserOwnerOrgNo = systemUser.SystemUserOrgNr.Get(OrganizationNumberFormat.Local),
                SystemUserName = null,
                Language = resolvedLanguage,
            },
            _ => throw new InvalidOperationException($"Unknown authentication type: {currentAuth.GetType().Name}"),
        };
    }

    private StepRequest CreateCommitProcessStateStep(Guid instanceGuid, ProcessStateChange processStateChange) =>
        CreateStep(instanceGuid, CommitProcessState.Key, new ProcessStateChangePayload(processStateChange));

    private StepRequest CreateEnqueueAuxiliaryWorkflowsStep(
        Guid instanceGuid,
        WorkflowEnqueueRequest auxiliaryEnqueueRequest
    ) =>
        CreateStep(
            instanceGuid,
            EnqueueAuxiliaryWorkflows.Key,
            new EnqueueAuxiliaryWorkflowsPayload(auxiliaryEnqueueRequest)
        );

    private static bool IsServiceTaskStep(StepRequest step) =>
        step.OperationId.StartsWith($"{ExecuteServiceTask.Key}:", StringComparison.Ordinal)
        || step.OperationId.StartsWith($"{MintMailbox.Key}:", StringComparison.Ordinal);

    /// <summary>
    /// Limits a step of the workflow that creates an instance to <see cref="InstantiationStepRetryDuration"/> of
    /// retries and <see cref="InstantiationStepMaxExecutionTime"/> an attempt, or less when the step asks for less.
    /// </summary>
    private static StepRequest WithInstantiationLimits(StepRequest step) =>
        step with
        {
            Command = step.Command with
            {
                MaxExecutionTime =
                    step.Command.MaxExecutionTime is { } ownTime && ownTime < InstantiationStepMaxExecutionTime
                        ? ownTime
                        : InstantiationStepMaxExecutionTime,
            },
            RetryStrategy = step.RetryStrategy is { } strategy
                ? strategy with
                {
                    MaxDuration =
                        strategy.MaxDuration is { } ownDuration && ownDuration < InstantiationStepRetryDuration
                            ? ownDuration
                            : InstantiationStepRetryDuration,
                }
                : RetryStrategy.Exponential(
                    baseInterval: TimeSpan.FromSeconds(1),
                    maxDelay: TimeSpan.FromSeconds(10),
                    maxDuration: InstantiationStepRetryDuration
                ),
        };

    /// <summary>
    /// A step of the transition's own, which runs for no task and declares no options, so it gets the command's
    /// default options and otherwise the engine's.
    /// </summary>
    private StepRequest CreateStep(Guid instanceGuid, string commandKey, CommandRequestPayload? payload = null) =>
        new PlannedStep
        {
            CommandKey = commandKey,
            OperationId = commandKey,
            Payload = payload,
        }.ToStepRequest(_stepOptionsResolver, _encryptor, instanceGuid);
}
