using System.Net;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine;

internal sealed class WorkflowEngineService : IWorkflowEngineService
{
    // A transition is only observed at a rung of this ladder, so the ladder decides both how long the
    // wait adds to a settled transition and how many collection reads a slow one costs. It polls at the
    // initial delay for as long as a synchronous completion is still plausible, then grows each delay by
    // the backoff percentage up to the cap, which bounds the reads a slow transition costs. Change none
    // of these without measuring both.
    private const int InitialWorkflowPollingDelayMs = 50;
    private const int WorkflowPollingTightWindowMs = 2_000;
    private const int WorkflowPollingBackoffPercent = 50;
    private const int MaxWorkflowPollingDelayMs = 2_000;

    // Mutable so tests can shrink the windows; production always runs the defaults.
    internal int WorkflowPollingTimeoutMs = 100_000;

    private readonly ProcessNextRequestFactory _processNextRequestFactory;
    private readonly IWorkflowEngineClient _workflowEngineClient;
    private readonly IInstanceClientWithStorageMetadata _instanceClient;
    private readonly AppIdentifier _appIdentifier;
    private readonly TimeProvider _timeProvider;

    public WorkflowEngineService(
        ProcessNextRequestFactory processNextRequestFactory,
        IWorkflowEngineClient workflowEngineClient,
        IInstanceClientWithStorageMetadata instanceClient,
        AppIdentifier appIdentifier
    )
        : this(processNextRequestFactory, workflowEngineClient, instanceClient, appIdentifier, TimeProvider.System) { }

    internal WorkflowEngineService(
        ProcessNextRequestFactory processNextRequestFactory,
        IWorkflowEngineClient workflowEngineClient,
        IInstanceClientWithStorageMetadata instanceClient,
        AppIdentifier appIdentifier,
        TimeProvider timeProvider
    )
    {
        _processNextRequestFactory = processNextRequestFactory;
        _workflowEngineClient = workflowEngineClient;
        _instanceClient = instanceClient;
        _appIdentifier = appIdentifier;
        _timeProvider = timeProvider;
    }

    public Task<ProcessNextWorkflowResult> EnqueueAndWaitForInitialProcessState(
        Instance instance,
        StorageVersionMetadata instanceVersions,
        ProcessStateChange processStateChange,
        string? state = null,
        bool isInstantiation = false,
        Dictionary<string, string>? prefill = null,
        InstantiationNotification? notification = null,
        string? language = null,
        CancellationToken cancellationToken = default
    ) =>
        EnqueueAndWaitForWorkflow(
            instance,
            () =>
                CreateWorkflowEnqueueEnvelope(
                    instance,
                    processStateChange,
                    CreateProcessNextIdempotencyKey(instance, instanceVersions),
                    state,
                    isInstantiation,
                    prefill,
                    notification,
                    language
                ),
            cancellationToken
        );

    public Task<ProcessNextWorkflowResult> EnqueueAndWaitForProcessNext(
        Instance instance,
        StorageVersionMetadata instanceVersions,
        string state,
        ProcessStateChange processStateChange,
        string? language,
        CancellationToken cancellationToken = default
    ) =>
        EnqueueAndWaitForWorkflow(
            instance,
            () =>
                _processNextRequestFactory.CreateAcquire(
                    instance,
                    processStateChange,
                    state,
                    CreateProcessNextIdempotencyKey(instance, instanceVersions),
                    language
                ),
            cancellationToken
        );

    public async Task<AcquireWorkflowResult> EnqueueAndWaitForAcquire(
        Instance instance,
        StorageVersionMetadata instanceVersions,
        string state,
        ProcessStateChange processStateChange,
        Actor actor,
        CancellationToken cancellationToken = default
    )
    {
        (Guid acquireWorkflowId, _) = await SubmitWorkflow(
            () =>
                Task.FromResult(
                    _processNextRequestFactory.CreateAcquire(
                        instance,
                        new AcquireProcessingStatusPayload(processStateChange),
                        processStateChange.NewProcessState?.CurrentTask?.ElementId,
                        state,
                        CreateProcessNextIdempotencyKey(instance, instanceVersions),
                        actor
                    )
                ),
            cancellationToken
        );

        WorkflowStatusResponse? acquireWorkflow = await WaitForWorkflowToFinish(acquireWorkflowId, cancellationToken);
        if (acquireWorkflow is null || IsActiveWorkflowStatus(acquireWorkflow))
        {
            return new AcquireWorkflowResult.NotCompleted(new WorkflowFailure { Kind = WorkflowFailureKind.Timeout });
        }

        // Only a completed acquire compared the instance. One that failed, such as one the acquirer rejected or one
        // condemned by an earlier failed workflow, says nothing about whether the instance changed.
        if (BuildWorkflowFailure([acquireWorkflow]) is { } failure)
        {
            return new AcquireWorkflowResult.NotCompleted(failure);
        }

        return new AcquireWorkflowResult.Completed(
            await _instanceClient.GetInstanceWithStorageMetadata(
                instance,
                StorageAuthenticationMethod.ServiceOwner(),
                cancellationToken
            )
        );
    }

    public async Task<ProcessNextWorkflowResult> EnqueueAndWaitForActionPipeline(
        Instance instance,
        StorageVersionMetadata instanceVersions,
        string state,
        PipelineId pipelineId,
        Actor actor,
        CancellationToken cancellationToken = default
    )
    {
        string action =
            pipelineId.Action
            ?? throw new ArgumentException($"{pipelineId} is not an action pipeline.", nameof(pipelineId));
        string? taskId = instance.Process?.CurrentTask?.ElementId;
        return await EnqueueAndWaitForWorkflow(
            instance,
            () =>
                Task.FromResult(
                    _processNextRequestFactory.CreateAcquire(
                        instance,
                        new AcquireForActionPipelinePayload(pipelineId.TaskType, action),
                        taskId,
                        state,
                        CreateProcessNextIdempotencyKey(instance, instanceVersions),
                        actor
                    )
                ),
            cancellationToken,
            // Once a later attempt parks, it holds the instance, which then no longer tells how this request's ended.
            parkedIsFinal: (chain, parkedWorkflows, _) =>
                Task.FromResult(
                    parkedWorkflows.All(workflow =>
                        !IsActionPipelineWorkflow(workflow) || IsPipelineWorkflowOfTheAttempt(chain, workflow)
                    )
                )
        );
    }

    public async Task<Guid?> FindActiveWorkflow(Instance instance, CancellationToken cancellationToken = default)
    {
        WorkflowCollectionDetailResponse? collection = await _workflowEngineClient.GetCollection(
            GetNamespace(),
            ProcessNextRequestFactory.CreateCollectionKey(new InstanceIdentifier(instance)),
            cancellationToken
        );
        return collection?.Heads.FirstOrDefault(IsActiveCollectionHeadStatus)?.DatabaseId;
    }

    public Task<ProcessNextWorkflowResult> WaitForActionPipelineMessage(
        Instance instance,
        Guid sinceWorkflowId,
        Guid mailboxId,
        long position,
        CancellationToken cancellationToken = default
    ) =>
        WaitForWorkflowCollectionAndRefetchInstance(
            instance,
            ProcessNextRequestFactory.CreateCollectionKey(new InstanceIdentifier(instance)),
            sinceWorkflowId,
            cancellationToken,
            parkedIsFinal: async (chain, parkedWorkflows, ct) =>
                await _workflowEngineClient.GetMailbox(GetNamespace(), mailboxId, ct) switch
                {
                    // Receiver p + 1 is enqueued only from inside receiver p's callback, after its save, so a
                    // receiver sequence past it means the receiver of this message has run.
                    { NextSeq: var nextSeq } when nextSeq > position + 1 => true,
                    // The engine still hands a closed mailbox's backlog to the receivers that follow, so a closed
                    // mailbox ends the wait only once this attempt's receivers are done.
                    { Status: MailboxStatus.Open } => false,
                    { } => !parkedWorkflows.Any(workflow => IsPipelineWorkflowOfTheAttempt(chain, workflow)),
                    // The engine no longer knows the mailbox, so its exchange ended long ago.
                    null => true,
                }
        );

    /// <param name="instance">The instance the workflow is enqueued for.</param>
    /// <param name="createEnvelope">Builds the enqueue request.</param>
    /// <param name="cancellationToken">Cancels the enqueue and the wait.</param>
    /// <param name="parkedIsFinal">A further condition a parked chain must meet to end the wait.</param>
    internal async Task<ProcessNextWorkflowResult> EnqueueAndWaitForWorkflow(
        Instance instance,
        Func<Task<WorkflowEnqueueEnvelope>> createEnvelope,
        CancellationToken cancellationToken,
        ParkedIsFinal? parkedIsFinal = null
    )
    {
        (Guid enqueuedWorkflowId, string collectionKey) = await SubmitWorkflow(createEnvelope, cancellationToken);

        return await WaitForWorkflowCollectionAndRefetchInstance(
            instance,
            collectionKey,
            sinceWorkflowId: enqueuedWorkflowId,
            cancellationToken,
            parkedIsFinal
        );
    }

    /// <summary>
    /// Builds and submits the workflow, and returns once the engine has accepted it.
    /// </summary>
    private async Task<(Guid WorkflowId, string CollectionKey)> SubmitWorkflow(
        Func<Task<WorkflowEnqueueEnvelope>> createEnvelope,
        CancellationToken cancellationToken
    )
    {
        WorkflowEnqueueEnvelope bundle;
        try
        {
            bundle = await createEnvelope();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw WorkflowSubmissionFailedException.NotAccepted(
                "Runtime failed to build the process-next workflow request before submitting it.",
                innerException: exception
            );
        }

        EnsureChainStartClaimsTheInstance(bundle.Request);

        string? collectionKey = bundle.CollectionKey;
        if (string.IsNullOrWhiteSpace(collectionKey))
        {
            throw new InvalidOperationException("Process-next workflow collection key was not created.");
        }

        Guid enqueuedWorkflowId;
        try
        {
            (enqueuedWorkflowId, _) = await EnqueueWorkflowEnvelope(bundle, collectionKey, cancellationToken);
        }
        catch (Exception exception) when (IsDefinitiveNotAccepted(exception, out HttpStatusCode? statusCode))
        {
            // A 409 means another call on the same instance version already submitted a different transition.
            throw WorkflowSubmissionFailedException.NotAccepted(
                "Workflow engine rejected the process-next workflow before accepting it.",
                statusCode,
                collectionKey,
                exception
            );
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Without an answer the workflow may or may not exist, and waiting cannot tell which. A retry on the
            // same instance version reuses the idempotency key, so it joins the workflow if it was accepted.
            throw WorkflowSubmissionFailedException.Unknown(
                "Workflow engine submission failed, and Runtime could not confirm whether the workflow was accepted.",
                GetStatusCode(exception),
                collectionKey,
                exception
            );
        }

        return (enqueuedWorkflowId, collectionKey);
    }

    public async Task<Guid> EnqueueDependentProcessNext(
        Instance instance,
        ProcessStateChange processStateChange,
        Guid dependsOnWorkflowId,
        string collectionKey,
        string state,
        Actor actor,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default
    ) =>
        await EnqueueDependentWorkflow(
            await _processNextRequestFactory.CreateDependent(
                instance,
                processStateChange,
                state,
                actor,
                [WorkflowRef.FromDatabaseId(dependsOnWorkflowId)],
                idempotencyKey ?? CreateDependentWorkflowIdempotencyKey(dependsOnWorkflowId)
            ),
            dependsOnWorkflowId,
            collectionKey,
            cancellationToken
        );

    public Task EnqueueDependentActionPipeline(
        Instance instance,
        PipelineId pipelineId,
        Guid dependsOnWorkflowId,
        string collectionKey,
        string state,
        Actor actor,
        CancellationToken cancellationToken = default
    ) =>
        EnqueueDependentWorkflow(
            _processNextRequestFactory.CreateDependentActionPipeline(
                instance,
                pipelineId,
                state,
                actor,
                [WorkflowRef.FromDatabaseId(dependsOnWorkflowId)],
                CreateDependentWorkflowIdempotencyKey(dependsOnWorkflowId)
            ),
            dependsOnWorkflowId,
            collectionKey,
            cancellationToken
        );

    public Task EnqueueRelease(
        Instance instance,
        Guid dependsOnWorkflowId,
        string collectionKey,
        string state,
        Actor actor,
        string idempotencyKey,
        CancellationToken cancellationToken = default
    ) =>
        EnqueueDependentWorkflow(
            _processNextRequestFactory.CreateDependentRelease(
                instance,
                state,
                actor,
                [WorkflowRef.FromDatabaseId(dependsOnWorkflowId)],
                idempotencyKey
            ),
            dependsOnWorkflowId,
            collectionKey,
            cancellationToken
        );

    public async Task<WorkflowTaskStatus> ResolveWorkflowTaskStatus(
        Instance instance,
        CancellationToken cancellationToken = default
    )
    {
        var idle = new WorkflowTaskStatus(WorkflowActivityStatus.Idle, TargetTask: null, Failure: null);

        ProcessElementInfo? currentTask = instance.Process?.CurrentTask;
        string? currentTaskId = currentTask?.ElementId;
        if (currentTask is null || string.IsNullOrEmpty(currentTaskId))
        {
            // Not started, or ended: there is no current task to annotate, so don't query the
            // engine. Known gap: the final (task -> end) transition's post-commit steps still run
            // AFTER `ended` is committed, and a terminal failure there parks the workflow as
            // ResumeRequired - but with CurrentTask null this resolver reports Idle, so that
            // failure never surfaces on a read. Detection is ops alerting on the engine's failed
            // workflows (see the live workflow-status ADR).
            return idle;
        }

        // A service task without workflow: only v8 leaves an instance idle in a service task. Failed, so the frontend
        // offers its retry. See docs/workflow-engine-integration.md#service-tasks-without-workflow.
        WorkflowTaskStatus Settled() =>
            ProcessStatusHelper.IsIdle(instance) && _processNextRequestFactory.IsServiceTask(currentTask.AltinnTaskType)
                ? new WorkflowTaskStatus(
                    WorkflowActivityStatus.Failed,
                    currentTaskId,
                    Failure: null,
                    ServiceTaskWithoutWorkflow: true
                )
                : idle;

        // The process-next collection key is deterministically the instance guid (see
        // ProcessNextRequestFactory), so the read path goes straight to the collection heads rather
        // than issuing label queries just to discover the key. If the key convention ever drifts,
        // GetCollection returns null and we degrade safely to Idle.
        string collectionKey = ProcessNextRequestFactory.CreateCollectionKey(new InstanceIdentifier(instance));
        WorkflowCollectionDetailResponse? collection = await _workflowEngineClient.GetCollection(
            GetNamespace(),
            collectionKey,
            cancellationToken: cancellationToken
        );
        if (collection is null || collection.Heads.Count == 0)
        {
            return Settled();
        }

        // A head that is active means a transition is in flight (processing); a head that failed
        // terminally means it needs resuming (failed). Active wins if both are somehow present.
        // Everything else (completed / abandoned heads) is settled.
        CollectionHeadStatus? activeHead = collection.Heads.FirstOrDefault(IsActiveCollectionHeadStatus);

        // A processing transition is fully described by the collection view: the head's labels carry
        // the target task, so it resolves in the single GetCollection call above. A Requeued head is
        // parked between automatic retry attempts (a previous attempt failed) - still Processing to
        // consumers, but flagged so a waiting UI can explain the longer wait honestly. The flag
        // flickers back off while a retry attempt is actively executing, which is fine: during a
        // long retry storm the workflow spends nearly all its time parked in Requeued.
        //
        // A Waiting head is also a long wait, but deliberately NOT flagged as Retrying: nothing
        // failed, the step is polling for an external outcome that has not arrived. Its hint is
        // waitingReason instead - the deferring task's own words for what it is waiting for, which
        // the engine populates on the head only while it is parked.
        if (activeHead is not null)
        {
            return new WorkflowTaskStatus(
                WorkflowActivityStatus.Processing,
                ExtractTargetTask(activeHead.Labels),
                Failure: null,
                AwaitingMessages: activeHead.Labels?.ContainsKey(ProcessNextRequestFactory.ActionPipelineLabel) == true,
                Retrying: activeHead.Status == PersistentItemStatus.Requeued,
                Progress: activeHead is { StepsCompleted: int completed, StepsTotal: int total and > 0 }
                    ? new WorkflowStepProgress(completed, total)
                    : null,
                StartedAt: activeHead.CreatedAt,
                ResumedAt: activeHead.ResumedAt,
                WaitingReason: activeHead.WaitingReason,
                CurrentTime: collection.CurrentTime,
                FailedAttempts: activeHead.FailedAttempts ?? 0,
                FirstFailedAt: activeHead.FirstFailedAt
            );
        }

        CollectionHeadStatus? resumeRequiredHead = collection.Heads.FirstOrDefault(
            IsResumeRequiredCollectionHeadStatus
        );
        if (resumeRequiredHead is null)
        {
            return Settled();
        }

        // A failed transition additionally needs its failure detail, which lives in the workflow's
        // steps - list the collection's workflows once to build it. The list goes through
        // ScopeToCurrentChain (no anchor) so failure classification here obeys the same scoping
        // rules as the enqueue wait: auxiliary workflows, which must never be classified as transition
        // failures (and so never picked as process/resume's target), are stripped in that one place.
        IReadOnlyList<WorkflowStatusResponse> collectionWorkflows = ScopeToCurrentChain(
            await _workflowEngineClient.ListWorkflows(
                GetNamespace(),
                collectionKey: collectionKey,
                cancellationToken: cancellationToken
            ),
            sinceWorkflowId: null
        );
        return new WorkflowTaskStatus(
            WorkflowActivityStatus.Failed,
            ExtractTargetTask(resumeRequiredHead.Labels)
                ?? ExtractTargetTask(collectionWorkflows, resumeRequiredHead.DatabaseId),
            BuildWorkflowFailure(collectionWorkflows)
        );
    }

    public async Task<ProcessNextWorkflowResult> ResumeAndWaitForWorkflow(
        Instance instance,
        Guid workflowId,
        CancellationToken cancellationToken = default
    )
    {
        string collectionKey = ProcessNextRequestFactory.CreateCollectionKey(new InstanceIdentifier(instance));
        await _workflowEngineClient.ResumeWorkflow(
            GetNamespace(),
            workflowId,
            cascade: true,
            cancellationToken: cancellationToken
        );
        return await WaitForWorkflowCollectionAndRefetchInstance(
            instance,
            collectionKey,
            sinceWorkflowId: workflowId,
            cancellationToken
        );
    }

    private async Task<Guid> EnqueueDependentWorkflow(
        WorkflowEnqueueEnvelope bundle,
        Guid dependsOnWorkflowId,
        string collectionKey,
        CancellationToken cancellationToken
    )
    {
        try
        {
            (Guid workflowId, _) = await EnqueueWorkflowEnvelope(bundle, collectionKey, cancellationToken);
            return workflowId;
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            // This key belongs to one persisted callback, not a new user request. Its accepted
            // continuation is authoritative if the acknowledgment was lost. Storage replay can
            // refresh incidental instance metadata, and state signing keys can rotate, so even a
            // deterministic transition may carry different state bytes on reconstruction.
            var workflows = await _workflowEngineClient.ListWorkflows(
                bundle.Namespace,
                collectionKey,
                cancellationToken: cancellationToken
            );
            string? sourceTask = bundle.Request.Labels?.GetValueOrDefault(
                ProcessNextRequestFactory.ProcessNextSourceTaskLabel
            );
            string? sourceFlow = bundle.Request.Labels?.GetValueOrDefault(
                ProcessNextRequestFactory.ProcessNextSourceFlowLabel
            );
            bool MatchesContinuation(WorkflowStatusResponse workflow) =>
                workflow.Namespace == bundle.Namespace
                && workflow.CollectionKey == collectionKey
                && workflow.IdempotencyKey == bundle.IdempotencyKey
                && workflow.OverallStatus != PersistentItemStatus.Abandoned
                && !IsAuxiliaryWorkflow(workflow)
                && workflow.Labels?.GetValueOrDefault(ProcessNextRequestFactory.ProcessNextSourceTaskLabel)
                    == sourceTask
                && workflow.Labels?.GetValueOrDefault(ProcessNextRequestFactory.ProcessNextSourceFlowLabel)
                    == sourceFlow;

            var candidates = workflows.Where(MatchesContinuation).ToArray();
            if (candidates.Length == 1)
            {
                // List responses omit dependencies. Read the detail to verify the parent and
                // recheck eligibility in case the candidate was abandoned after the list read.
                var accepted = await _workflowEngineClient.GetWorkflow(
                    bundle.Namespace,
                    candidates[0].DatabaseId,
                    cancellationToken
                );
                if (
                    accepted is not null
                    && MatchesContinuation(accepted)
                    && accepted.Dependencies?.ContainsKey(dependsOnWorkflowId) == true
                )
                {
                    return accepted.DatabaseId;
                }
            }
            throw;
        }
    }

    private Task<WorkflowEnqueueEnvelope> CreateWorkflowEnqueueEnvelope(
        Instance instance,
        ProcessStateChange processStateChange,
        string idempotencyKey,
        string? state = null,
        bool isInstantiation = false,
        Dictionary<string, string>? prefill = null,
        InstantiationNotification? notification = null,
        string? language = null
    ) =>
        _processNextRequestFactory.CreateChainInitiating(
            instance,
            processStateChange,
            idempotencyKey,
            state,
            isInstantiation: isInstantiation,
            prefill: prefill,
            notification: notification,
            language: language
        );

    private async Task<(Guid WorkflowId, string? CollectionKey)> EnqueueWorkflowEnvelope(
        WorkflowEnqueueEnvelope bundle,
        string? effectiveCollectionKey,
        CancellationToken cancellationToken
    )
    {
        WorkflowEnqueueResponse.Accepted response = await _workflowEngineClient.EnqueueWorkflows(
            bundle.Namespace,
            bundle.IdempotencyKey,
            effectiveCollectionKey,
            bundle.Request,
            cancellationToken
        );

        return (response.Workflows[0].DatabaseId, effectiveCollectionKey);
    }

    /// <summary>Whether a parked chain's wait may end, given the chain and its parked workflows.</summary>
    internal delegate Task<bool> ParkedIsFinal(
        IReadOnlyList<WorkflowStatusResponse> chain,
        IReadOnlyList<WorkflowStatusResponse> parkedWorkflows,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Polls the workflow collection until the anchored chain settles, then refetches the instance and
    /// classifies the outcome. Two early exits shortcut the full wait: a <em>parked</em> chain — every
    /// active workflow in it is <c>Waiting</c> because a service task deferred, or <c>Held</c> because
    /// a mailbox receive workflow is waiting for its message — is released as a parked success on the first
    /// poll that sees it and <paramref name="parkedIsFinal"/> holds for it, and a chain that is
    /// neither settled nor parked when <see cref="WorkflowPollingTimeoutMs"/> runs out is reported as a
    /// <see cref="WorkflowFailureKind.Timeout"/>.
    /// </summary>
    private async Task<ProcessNextWorkflowResult> WaitForWorkflowCollectionAndRefetchInstance(
        Instance instance,
        string collectionKey,
        Guid sinceWorkflowId,
        CancellationToken cancellationToken,
        ParkedIsFinal? parkedIsFinal = null
    )
    {
        long startedAt = _timeProvider.GetTimestamp();
        int currentDelayMs = InitialWorkflowPollingDelayMs;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_timeProvider.GetElapsedTime(startedAt) >= TimeSpan.FromMilliseconds(WorkflowPollingTimeoutMs))
            {
                return await CreatePollingTimeoutResult(instance, collectionKey, sinceWorkflowId, cancellationToken);
            }

            WorkflowCollectionDetailResponse? collection = await _workflowEngineClient.GetCollection(
                GetNamespace(),
                collectionKey,
                cancellationToken: cancellationToken
            );
            if (collection?.Heads.Count > 0)
            {
                if (!collection.Heads.Any(IsActiveCollectionHeadStatus))
                {
                    IReadOnlyList<WorkflowStatusResponse> collectionWorkflows =
                        await _workflowEngineClient.ListWorkflows(
                            GetNamespace(),
                            collectionKey: collectionKey,
                            cancellationToken: cancellationToken
                        );
                    IReadOnlyList<WorkflowStatusResponse> currentChain = ScopeToCurrentChain(
                        collectionWorkflows,
                        sinceWorkflowId
                    );

                    if (!currentChain.Any(IsActiveWorkflowStatus))
                    {
                        InstanceWithStorageMetadata freshInstance =
                            await _instanceClient.GetInstanceWithStorageMetadata(
                                instance,
                                cancellationToken: cancellationToken
                            );
                        return new ProcessNextWorkflowResult(
                            freshInstance.Instance,
                            freshInstance.Metadata,
                            BuildWorkflowFailure(currentChain),
                            HasCommittedProcessState(currentChain),
                            AnchorHasDependent: HasDependentOf(currentChain, sinceWorkflowId)
                        );
                    }
                }
                else if (collection.Heads.Where(IsActiveCollectionHeadStatus).All(IsParkedCollectionHeadStatus))
                {
                    // Parked (deferring task, or a Held receiver) may last its whole budget; holding the request would
                    // misreport a designed wait as a timeout. Both are post-commit by construction, so the ordinary
                    // success shape applies and the read-path annotation takes over.
                    IReadOnlyList<WorkflowStatusResponse> currentChain = ScopeToCurrentChain(
                        await _workflowEngineClient.ListWorkflows(
                            GetNamespace(),
                            collectionKey: collectionKey,
                            cancellationToken: cancellationToken
                        ),
                        sinceWorkflowId
                    );

                    List<WorkflowStatusResponse> activeWorkflows = currentChain.Where(IsActiveWorkflowStatus).ToList();
                    bool anchoredChainParked =
                        activeWorkflows.Count > 0 && activeWorkflows.TrueForAll(IsParkedWorkflowStatus);

                    // The committed-state guard is defensive: should a pre-commit step ever learn to
                    // defer, fall through to the ordinary wait (and its timeout) rather than returning a
                    // process state that does not exist yet. An action pipeline commits no process state, so a
                    // chain parked only on action pipeline workflows returns too.
                    bool processStateCommitted = HasCommittedProcessState(currentChain);
                    if (
                        anchoredChainParked
                        && (processStateCommitted || activeWorkflows.TrueForAll(IsActionPipelineWorkflow))
                        && (
                            parkedIsFinal is null
                            || await parkedIsFinal(currentChain, activeWorkflows, cancellationToken)
                        )
                    )
                    {
                        InstanceWithStorageMetadata freshInstance =
                            await _instanceClient.GetInstanceWithStorageMetadata(
                                instance,
                                cancellationToken: cancellationToken
                            );
                        return new ProcessNextWorkflowResult(
                            freshInstance.Instance,
                            freshInstance.Metadata,
                            WorkflowFailure: null,
                            processStateCommitted,
                            Parked: true,
                            AnchorHasDependent: HasDependentOf(currentChain, sinceWorkflowId)
                        );
                    }
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(currentDelayMs), _timeProvider, cancellationToken);
            currentDelayMs = GetNextPollDelayMs(startedAt, currentDelayMs);
        }
    }

    /// <summary>
    /// Polls one workflow until it is no longer active, or until <see cref="WorkflowPollingTimeoutMs"/> has passed.
    /// </summary>
    /// <returns>The workflow as the last poll read it, or null if the engine did not find it.</returns>
    private async Task<WorkflowStatusResponse?> WaitForWorkflowToFinish(
        Guid workflowId,
        CancellationToken cancellationToken
    )
    {
        long startedAt = _timeProvider.GetTimestamp();
        int currentDelayMs = InitialWorkflowPollingDelayMs;

        while (true)
        {
            WorkflowStatusResponse? workflow = await _workflowEngineClient.GetWorkflow(
                GetNamespace(),
                workflowId,
                cancellationToken
            );
            if (
                (workflow is not null && !IsActiveWorkflowStatus(workflow))
                || _timeProvider.GetElapsedTime(startedAt) >= TimeSpan.FromMilliseconds(WorkflowPollingTimeoutMs)
            )
            {
                return workflow;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(currentDelayMs), _timeProvider, cancellationToken);
            currentDelayMs = GetNextPollDelayMs(startedAt, currentDelayMs);
        }
    }

    /// <summary>
    /// The delay before the next poll of a wait that started at <paramref name="startedAt"/>, following the ladder at
    /// the top of this class.
    /// </summary>
    private int GetNextPollDelayMs(long startedAt, int currentDelayMs) =>
        _timeProvider.GetElapsedTime(startedAt) < TimeSpan.FromMilliseconds(WorkflowPollingTightWindowMs)
            ? InitialWorkflowPollingDelayMs
            : Math.Min(
                currentDelayMs + (currentDelayMs * WorkflowPollingBackoffPercent / 100),
                MaxWorkflowPollingDelayMs
            );

    private async Task<ProcessNextWorkflowResult> CreatePollingTimeoutResult(
        Instance instance,
        string collectionKey,
        Guid sinceWorkflowId,
        CancellationToken cancellationToken
    )
    {
        InstanceWithStorageMetadata freshInstance = await _instanceClient.GetInstanceWithStorageMetadata(
            instance,
            cancellationToken: cancellationToken
        );
        IReadOnlyList<WorkflowStatusResponse> currentChain = ScopeToCurrentChain(
            await _workflowEngineClient.ListWorkflows(
                GetNamespace(),
                collectionKey: collectionKey,
                cancellationToken: cancellationToken
            ),
            sinceWorkflowId
        );
        return new ProcessNextWorkflowResult(
            freshInstance.Instance,
            freshInstance.Metadata,
            new WorkflowFailure { Kind = WorkflowFailureKind.Timeout },
            HasCommittedProcessState(currentChain)
        );
    }

    /// <summary>
    /// Scopes collection workflows to the chain started by <paramref name="sinceWorkflowId"/>: that
    /// workflow and everything created after it (e.g. service-task continuations). The collection is
    /// shared by every transition of the instance, so older workflows - completed earlier
    /// transitions, or terminally failed workflows that were written off - must not influence the
    /// current wait's failure reporting. The anchor itself is matched by id and other workflows by a
    /// strictly-newer timestamp, so a stale workflow sharing the anchor's exact timestamp cannot
    /// leak in (dependents are enqueued after the anchor's steps have run, so they are always
    /// meaningfully newer). Falls back to the full list when the anchor is unknown or not present.
    /// Auxiliary workflows are excluded from every path: the process never waits on them, so they
    /// must not extend the wait or be classified as transition failures. Exclusion cannot rely on
    /// the timestamp filter alone - a same-batch auxiliary workflow shares the anchor's timestamp,
    /// but a dependent batch's auxiliary workflow is strictly newer and would otherwise leak into
    /// the chain.
    /// </summary>
    internal static IReadOnlyList<WorkflowStatusResponse> ScopeToCurrentChain(
        IReadOnlyList<WorkflowStatusResponse> workflows,
        Guid? sinceWorkflowId
    )
    {
        IReadOnlyList<WorkflowStatusResponse> primaryWorkflows = workflows.Any(IsAuxiliaryWorkflow)
            ? workflows.Where(workflow => !IsAuxiliaryWorkflow(workflow)).ToList()
            : workflows;

        if (sinceWorkflowId is null)
        {
            return primaryWorkflows;
        }

        WorkflowStatusResponse? anchor = primaryWorkflows.FirstOrDefault(workflow =>
            workflow.DatabaseId == sinceWorkflowId
        );
        if (anchor is null)
        {
            return primaryWorkflows;
        }

        return primaryWorkflows
            .Where(workflow => workflow.DatabaseId == anchor.DatabaseId || workflow.CreatedAt > anchor.CreatedAt)
            .ToList();
    }

    /// <summary>
    /// Identifies the auxiliary workflows a transition may schedule (one per auxiliary step) by the
    /// <see cref="WorkflowStatusResponse.Role"/> the engine reports. An auxiliary workflow runs beside the
    /// process: it never blocks or moves it. The
    /// <see cref="ProcessNextRequestFactory.AuxiliaryOperationIdPrefix"/> OperationId marker is purely a
    /// human-readable naming convention for ops queries and logs, not load-bearing for identification.
    /// </summary>
    internal static bool IsAuxiliaryWorkflow(WorkflowStatusResponse workflow) =>
        workflow.Role == WorkflowRole.Auxiliary;

    private string GetNamespace() => $"{_appIdentifier.Org}/{_appIdentifier.App}";

    // Waiting counts as active: a step that deferred while awaiting an external outcome is still
    // mid-transition, holding no lease but owning the process. Reading it as settled would let the
    // wait return success on an uncommitted transition and let the next action start on top of it.
    // Held counts for the same reason, and is the stronger case: a parked receiver is the whole of what
    // remains of its transition, so reading it as settled is exactly the early execution the frontier
    // convention prevents.
    private static bool IsActiveWorkflowStatus(WorkflowStatusResponse workflow) =>
        workflow.OverallStatus
            is PersistentItemStatus.Enqueued
                or PersistentItemStatus.Processing
                or PersistentItemStatus.Requeued
                or PersistentItemStatus.Waiting
                or PersistentItemStatus.Held;

    private static bool IsActiveCollectionHeadStatus(CollectionHeadStatus workflow) =>
        workflow.Status
            is PersistentItemStatus.Enqueued
                or PersistentItemStatus.Processing
                or PersistentItemStatus.Requeued
                or PersistentItemStatus.Waiting
                or PersistentItemStatus.Held;

    // Parked: active with nothing running and nothing scheduled — waiting on the outside world.
    private static bool IsParkedCollectionHeadStatus(CollectionHeadStatus workflow) =>
        workflow.Status is PersistentItemStatus.Waiting or PersistentItemStatus.Held;

    private static bool IsParkedWorkflowStatus(WorkflowStatusResponse workflow) =>
        workflow.OverallStatus is PersistentItemStatus.Waiting or PersistentItemStatus.Held;

    private static bool IsResumeRequiredCollectionHeadStatus(CollectionHeadStatus workflow) =>
        workflow.Status
            is PersistentItemStatus.Failed
                or PersistentItemStatus.Canceled
                or PersistentItemStatus.DependencyFailed;

    /// <summary>
    /// Reads the target task's element id from a set of process-next labels
    /// (<c>processNextTargetTask</c>). Returns null when the label is absent.
    /// </summary>
    private static string? ExtractTargetTask(Dictionary<string, string>? labels) =>
        labels?.GetValueOrDefault(ProcessNextRequestFactory.ProcessNextTargetTaskLabel) is { Length: > 0 } targetTask
            ? targetTask
            : null;

    /// <summary>
    /// Reads the target task from the process-next workflow behind a collection head (fallback used
    /// when the head status did not carry labels). Prefers the workflow matching the head; falls back
    /// to the newest.
    /// </summary>
    private static string? ExtractTargetTask(IReadOnlyList<WorkflowStatusResponse> workflows, Guid headDatabaseId)
    {
        WorkflowStatusResponse? workflow =
            workflows.FirstOrDefault(candidate => candidate.DatabaseId == headDatabaseId)
            ?? workflows.OrderByDescending(candidate => candidate.CreatedAt).FirstOrDefault();

        return ExtractTargetTask(workflow?.Labels);
    }

    /// <summary>
    /// Refuses a chain start whose primary workflow does not claim the instance first. Only a callback of the chain
    /// that holds the instance may enqueue other work on it; see <c>AGENTS.md</c> in this folder.
    /// </summary>
    internal static void EnsureChainStartClaimsTheInstance(WorkflowEnqueueRequest request)
    {
        foreach (WorkflowRequest workflow in request.Workflows.Where(static workflow => workflow.IsHead is not false))
        {
            string? firstCommand = workflow.Steps.FirstOrDefault()?.Command is { Type: "app", Data: { } data }
                ? data.Deserialize<AppCommandData>()?.CommandKey
                : null;
            if (firstCommand != ProcessingStatusAcquirer.Key)
            {
                throw new InvalidOperationException(
                    $"Workflow '{workflow.OperationId}' would start a chain on the instance without "
                        + $"{ProcessingStatusAcquirer.Key} as its first step."
                );
            }
        }
    }

    private static bool IsActionPipelineWorkflow(WorkflowStatusResponse workflow) =>
        workflow.Labels?.ContainsKey(ProcessNextRequestFactory.ActionPipelineLabel) == true;

    /// <summary>
    /// Whether <paramref name="workflow"/> runs the action pipeline attempt that <paramref name="chain"/> starts with,
    /// not a later one. The first workflow without the label after one with it ends the attempt: the after-workflow,
    /// the release workflow or the next acquire.
    /// </summary>
    private static bool IsPipelineWorkflowOfTheAttempt(
        IReadOnlyList<WorkflowStatusResponse> chain,
        WorkflowStatusResponse workflow
    )
    {
        if (!IsActionPipelineWorkflow(workflow))
        {
            return false;
        }

        DateTimeOffset? attemptEnd = chain
            .OrderBy(candidate => candidate.CreatedAt)
            .SkipWhile(candidate => !IsActionPipelineWorkflow(candidate))
            .FirstOrDefault(candidate => !IsActionPipelineWorkflow(candidate))
            ?.CreatedAt;
        return attemptEnd is null || workflow.CreatedAt < attemptEnd;
    }

    private static bool HasDependentOf(IReadOnlyList<WorkflowStatusResponse> workflows, Guid workflowId) =>
        workflows.Any(workflow => workflow.IdempotencyKey == CreateDependentWorkflowIdempotencyKey(workflowId));

    /// <summary>
    /// Whether the transition the chain belongs to has committed its process state: a completed
    /// <see cref="CommitProcessState"/> step, or a workflow a service task step enqueued, which only runs after the
    /// commit. A resumed later item's chain holds only the latter, since its transition committed in an older workflow.
    /// </summary>
    private static bool HasCommittedProcessState(IReadOnlyList<WorkflowStatusResponse> hierarchyWorkflows) =>
        hierarchyWorkflows.Any(workflow =>
            IsServiceTaskSuccessor(workflow)
            || workflow.Steps.Any(step => IsCommitStep(step) && step.Status == PersistentItemStatus.Completed)
        );

    /// <summary>
    /// A workflow the relay enqueued for a service task's later pipeline item or a reply: it runs a service task step
    /// and commits no transition of its own. Told by its steps, not by its operation ID, which is a display name. An
    /// action pipeline's workflows run the same steps but follow no transition, so their label rules them out.
    /// </summary>
    private static bool IsServiceTaskSuccessor(WorkflowStatusResponse workflow) =>
        workflow.Steps.Any(step => step.OperationId.StartsWith($"{ExecuteServiceTask.Key}:", StringComparison.Ordinal))
        && !workflow.Steps.Any(IsCommitStep)
        && !IsActionPipelineWorkflow(workflow);

    private static bool IsCommitStep(StepStatusResponse step) => step.OperationId == CommitProcessState.Key;

    internal static WorkflowFailure? BuildWorkflowFailure(IReadOnlyList<WorkflowStatusResponse> hierarchyWorkflows)
    {
        // A newer enqueue supersedes an abandoned workflow; without one, the action never ran.
        WorkflowStatusResponse? newestWorkflow = hierarchyWorkflows
            .OrderByDescending(workflow => workflow.CreatedAt)
            .FirstOrDefault();
        if (newestWorkflow?.OverallStatus == PersistentItemStatus.Abandoned)
        {
            return new WorkflowFailure
            {
                Kind = WorkflowFailureKind.EngineFault,
                WorkflowId = newestWorkflow.DatabaseId,
                WorkflowOperationId = newestWorkflow.OperationId,
                LastError = new WorkflowFailureError
                {
                    Timestamp = newestWorkflow.UpdatedAt ?? newestWorkflow.CreatedAt,
                    Message = "The workflow was abandoned before the process action completed. Try the action again.",
                    WasRetryable = true,
                },
            };
        }

        WorkflowStatusResponse? stepFailedWorkflow = hierarchyWorkflows.FirstOrDefault(workflow =>
            workflow.OverallStatus == PersistentItemStatus.Failed
            && workflow.Steps.Any(step => step.Status == PersistentItemStatus.Failed)
        );
        if (stepFailedWorkflow is not null)
        {
            StepStatusResponse failedStep = stepFailedWorkflow.Steps.First(step =>
                step.Status == PersistentItemStatus.Failed
            );
            return new WorkflowFailure
            {
                Kind = WorkflowFailureKind.StepFailed,
                WorkflowId = stepFailedWorkflow.DatabaseId,
                WorkflowOperationId = stepFailedWorkflow.OperationId,
                StepOperationId = failedStep.OperationId,
                CommandType = failedStep.Command.Type,
                RetryCount = failedStep.RetryCount,
                LastError = ToWorkflowFailureError(failedStep.ErrorHistory?.LastOrDefault()),
                RetryAction = "resumeWorkflow",
                RetryTargetWorkflowId = stepFailedWorkflow.DatabaseId,
            };
        }

        // Resume cascades only to dependents, so their failed or canceled prerequisite must be selected first.
        WorkflowStatusResponse? engineFaultWorkflow = hierarchyWorkflows.FirstOrDefault(workflow =>
            workflow.OverallStatus is PersistentItemStatus.Failed or PersistentItemStatus.Canceled
        );
        if (engineFaultWorkflow is not null)
        {
            StepStatusResponse? firstFailedStep = engineFaultWorkflow.Steps.FirstOrDefault(step =>
                step.Status == PersistentItemStatus.Failed
            );
            return new WorkflowFailure
            {
                Kind = WorkflowFailureKind.EngineFault,
                WorkflowId = engineFaultWorkflow.DatabaseId,
                WorkflowOperationId = engineFaultWorkflow.OperationId,
                StepOperationId = firstFailedStep?.OperationId,
                CommandType = firstFailedStep?.Command.Type,
                RetryCount = firstFailedStep?.RetryCount,
                LastError = ToWorkflowFailureError(firstFailedStep?.ErrorHistory?.LastOrDefault()),
            };
        }

        WorkflowStatusResponse? dependencyFailedWorkflow = hierarchyWorkflows.FirstOrDefault(workflow =>
            workflow.OverallStatus == PersistentItemStatus.DependencyFailed
        );
        if (dependencyFailedWorkflow is not null)
        {
            return new WorkflowFailure
            {
                Kind = WorkflowFailureKind.DependencyFailed,
                WorkflowId = dependencyFailedWorkflow.DatabaseId,
                WorkflowOperationId = dependencyFailedWorkflow.OperationId,
            };
        }

        return null;
    }

    private static WorkflowFailureError? ToWorkflowFailureError(ErrorEntry? errorEntry) =>
        errorEntry is null
            ? null
            : new WorkflowFailureError
            {
                Timestamp = errorEntry.Timestamp,
                Message = ExtractCallbackErrorDetail(errorEntry.Message),
                HttpStatusCode = errorEntry.HttpStatusCode,
                WasRetryable = errorEntry.WasRetryable,
            };

    /// <summary>
    /// The engine records a failed app callback as e.g.
    /// <c>AppCommand failed with client error UnprocessableEntity: {ProblemDetails json}</c>.
    /// This message surfaces all the way to the end user (the frontend shows the failure as a
    /// notification), so extract the ProblemDetails <c>detail</c> - the human-readable reason,
    /// e.g. a service task's failure message - when the engine message embeds one. Falls back to
    /// the raw engine message otherwise.
    /// </summary>
    internal static string ExtractCallbackErrorDetail(string message)
    {
        int jsonStart = message.IndexOf('{');
        if (jsonStart < 0)
        {
            return message;
        }

        try
        {
            using var doc = JsonDocument.Parse(message[jsonStart..]);
            if (
                doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("detail", out var detail)
                && detail.ValueKind == JsonValueKind.String
                && detail.GetString() is { Length: > 0 } detailText
            )
            {
                return detailText;
            }
        }
        catch (JsonException)
        {
            // Not an embedded JSON payload - use the message as-is.
        }

        return message;
    }

    internal static string CreateProcessNextIdempotencyKey(Instance instance, StorageVersionMetadata instanceVersions)
    {
        int instanceVersion =
            instanceVersions.InstanceVersion
            ?? throw new InvalidOperationException(
                "Process-next workflow enqueue requires the authoritative instance version captured in callback state."
            );
        InstanceIdentifier instanceIdentifier = new(instance);
        return $"process-next-operation-{instanceIdentifier.InstanceGuid:N}-{instanceVersion}";
    }

    internal static string CreateDependentWorkflowIdempotencyKey(Guid dependsOnWorkflowId) =>
        $"process-next-dependent-{dependsOnWorkflowId:N}";

    private static bool IsDefinitiveNotAccepted(Exception exception, out HttpStatusCode? statusCode)
    {
        statusCode = GetStatusCode(exception);
        return statusCode is not null && (int)statusCode.Value < 500;
    }

    private static HttpStatusCode? GetStatusCode(Exception exception) =>
        exception is HttpRequestException httpRequestException ? httpRequestException.StatusCode : null;
}
