using System.Net;
using System.Text.Json;
using Altinn.App.Core.Helpers;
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
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.WorkflowEngine;

internal sealed class WorkflowEngineService : IWorkflowEngineService
{
    // Mutable so tests can shrink the windows; production always runs the defaults.
    internal int WorkflowWaitTimeoutMs = 100_000;

    /// <summary>
    /// How long the workflow that creates an instance may take, from when it is built. It ends well inside
    /// <see cref="WorkflowWaitTimeoutMs"/>, so the engine has failed or completed the workflow by the time the request
    /// stops waiting, and the request answers with the outcome. An instance that starts in a service task gets no
    /// deadline, since the task's first item runs in that workflow.
    /// </summary>
    internal static readonly TimeSpan InstantiationDeadline = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the request that creates an instance waits for the instance to be created. A creation that has not
    /// finished by then is aborted. It is a margin longer than <see cref="InstantiationDeadline"/>, so that the engine
    /// fails the workflow first and the request answers with the workflow's own failure. It is what stops a creation
    /// that has no deadline, or that the engine has not failed in time.
    /// </summary>
    internal int InstanceCreationTimeoutMs = 75_000;

    private readonly ProcessNextRequestFactory _processNextRequestFactory;
    private readonly IWorkflowEngineClient _workflowEngineClient;
    private readonly IInstanceClientWithStorageMetadata _instanceClient;
    private readonly AppIdentifier _appIdentifier;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WorkflowEngineService> _logger;

    public WorkflowEngineService(
        ProcessNextRequestFactory processNextRequestFactory,
        IWorkflowEngineClient workflowEngineClient,
        IInstanceClientWithStorageMetadata instanceClient,
        AppIdentifier appIdentifier,
        ILogger<WorkflowEngineService> logger
    )
        : this(
            processNextRequestFactory,
            workflowEngineClient,
            instanceClient,
            appIdentifier,
            logger,
            TimeProvider.System
        ) { }

    internal WorkflowEngineService(
        ProcessNextRequestFactory processNextRequestFactory,
        IWorkflowEngineClient workflowEngineClient,
        IInstanceClientWithStorageMetadata instanceClient,
        AppIdentifier appIdentifier,
        ILogger<WorkflowEngineService> logger,
        TimeProvider timeProvider
    )
    {
        _processNextRequestFactory = processNextRequestFactory;
        _workflowEngineClient = workflowEngineClient;
        _instanceClient = instanceClient;
        _appIdentifier = appIdentifier;
        _logger = logger;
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
                _processNextRequestFactory.CreateChainInitiating(
                    instance,
                    processStateChange,
                    CreateProcessNextIdempotencyKey(instance, instanceVersions),
                    state,
                    isInstantiation: isInstantiation,
                    prefill: prefill,
                    notification: notification,
                    language: language,
                    deadline: isInstantiation ? _timeProvider.GetUtcNow().Add(InstantiationDeadline) : null
                ),
            cancellationToken,
            creatingInstance: isInstantiation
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

    /// <param name="instance">The instance the workflow is enqueued for.</param>
    /// <param name="createEnvelope">Builds the enqueue request.</param>
    /// <param name="cancellationToken">Cancels the enqueue and the wait.</param>
    /// <param name="creatingInstance">Whether the workflow creates the instance.</param>
    internal async Task<ProcessNextWorkflowResult> EnqueueAndWaitForWorkflow(
        Instance instance,
        Func<Task<WorkflowEnqueueEnvelope>> createEnvelope,
        CancellationToken cancellationToken,
        bool creatingInstance = false
    )
    {
        WorkflowEnqueueEnvelope bundle;
        try
        {
            bundle = await createEnvelope();
        }
        // A caller the factory refuses gets that answer, not a failed submission.
        catch (Exception exception)
            when (exception is not ServiceException && !cancellationToken.IsCancellationRequested)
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

        return await WaitForWorkflowCollectionAndRefetchInstance(
            instance,
            collectionKey,
            sinceWorkflowId: enqueuedWorkflowId,
            cancellationToken,
            creatingInstance
        );
    }

    public Task<Guid> EnqueueDependentProcessNext(
        Instance instance,
        ProcessStateChange processStateChange,
        Guid dependsOnWorkflowId,
        string collectionKey,
        string state,
        Actor actor,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default
    ) =>
        EnqueueDependentWorkflow(
            instance,
            processStateChange,
            dependsOnWorkflowId,
            collectionKey,
            state,
            actor,
            idempotencyKey,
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
        Instance instance,
        ProcessStateChange processStateChange,
        Guid dependsOnWorkflowId,
        string collectionKey,
        string state,
        Actor actor,
        string? idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        WorkflowEnqueueEnvelope bundle = await _processNextRequestFactory.CreateDependent(
            instance,
            processStateChange,
            state,
            actor,
            [WorkflowRef.FromDatabaseId(dependsOnWorkflowId)],
            idempotencyKey ?? CreateDependentWorkflowIdempotencyKey(dependsOnWorkflowId)
        );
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

    /// <summary>
    /// Waits until the anchored chain settles, then refetches the instance and classifies the outcome. The wait
    /// decides on each snapshot of the collection's event stream, which <see cref="CollectionEventFollower"/> opens
    /// again after a failed attempt. Two early exits shortcut the full wait: a <em>parked</em> chain — every active
    /// workflow in it is <c>Waiting</c> because a service task deferred, or <c>Held</c> because a mailbox receive
    /// workflow is waiting for its message — is released as a committed, parked success on the first snapshot that
    /// shows it, and a chain that is neither settled nor parked when <see cref="WorkflowWaitTimeoutMs"/> runs out or
    /// the stream falls silent a second time is reported as a <see cref="WorkflowFailureKind.Timeout"/>.
    /// A workflow that creates an instance has <see cref="InstanceCreationTimeoutMs"/> to create it. When it fails,
    /// or the wait for it ends before the instance is created, the result names it in
    /// <see cref="ProcessNextWorkflowResult.UnfinishedCreationWorkflowId"/>.
    /// </summary>
    private async Task<ProcessNextWorkflowResult> WaitForWorkflowCollectionAndRefetchInstance(
        Instance instance,
        string collectionKey,
        Guid sinceWorkflowId,
        CancellationToken cancellationToken,
        bool creatingInstance = false
    )
    {
        var events = new CollectionEventFollower(
            _workflowEngineClient,
            GetNamespace(),
            collectionKey,
            _timeProvider,
            _logger
        );
        using var deadline = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(WorkflowWaitTimeoutMs),
            _timeProvider
        );
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        bool streamFellSilent = false;
        if (creatingInstance)
        {
            using var creationDeadline = new CancellationTokenSource(
                TimeSpan.FromMilliseconds(InstanceCreationTimeoutMs),
                _timeProvider
            );
            using var creating = CancellationTokenSource.CreateLinkedTokenSource(waiting.Token, creationDeadline.Token);
            if (
                await FollowUntilDecided(
                    events,
                    instance,
                    collectionKey,
                    sinceWorkflowId,
                    creatingInstance,
                    creating.Token,
                    cancellationToken
                ) is
                { } created
            )
            {
                return created;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (await TryGiveUpCreation(instance, collectionKey, sinceWorkflowId, cancellationToken) is { } givenUp)
            {
                LogFailedStreamAttempts(collectionKey, events, decided: false);
                return givenUp;
            }

            streamFellSilent = !creating.IsCancellationRequested;
        }

        // An instance that is created leaves the rest of the wait to what its workflow has left: the enqueue of the
        // auxiliary workflows, or a service task that is its first task
        if (
            !streamFellSilent
            && await FollowUntilDecided(
                events,
                instance,
                collectionKey,
                sinceWorkflowId,
                creatingInstance,
                waiting.Token,
                cancellationToken
            )
                is { } result
        )
        {
            return result;
        }

        cancellationToken.ThrowIfCancellationRequested();
        LogFailedStreamAttempts(collectionKey, events, decided: false);
        return await CreateTimeoutResult(instance, collectionKey, sinceWorkflowId, cancellationToken);
    }

    /// <summary>
    /// Follows the event stream until a snapshot decides the wait, or until <paramref name="following"/> is canceled
    /// or the stream gives up, which both return <see langword="null"/>.
    /// </summary>
    private async Task<ProcessNextWorkflowResult?> FollowUntilDecided(
        CollectionEventFollower events,
        Instance instance,
        string collectionKey,
        Guid sinceWorkflowId,
        bool creatingInstance,
        CancellationToken following,
        CancellationToken cancellationToken
    )
    {
        await foreach (WorkflowCollectionDetailResponse collection in events.Follow(following))
        {
            try
            {
                // Deciding runs on the caller's token: a snapshot that arrived within the budget is decided in full
                if (
                    await TryCompleteWait(
                        instance,
                        collectionKey,
                        sinceWorkflowId,
                        collection,
                        creatingInstance,
                        cancellationToken
                    ) is
                    { } result
                )
                {
                    LogFailedStreamAttempts(collectionKey, events, decided: true);
                    return result;
                }
            }
            catch (Exception exception) when (creatingInstance && IsTransientReadFailure(exception, cancellationToken))
            {
                // A read that failed says nothing about the workflow. Failing the request on it would leave an
                // instance that the caller was never told about, so the next snapshot is decided afresh.
                _logger.LogDebug(
                    exception,
                    "A read failed while deciding a snapshot of workflow collection {CollectionKey}.",
                    collectionKey
                );
            }
        }

        return null;
    }

    private void LogFailedStreamAttempts(string collectionKey, CollectionEventFollower events, bool decided)
    {
        if (events.FailedAttempts == 0)
        {
            return;
        }

        _logger.Log(
            decided ? LogLevel.Information : LogLevel.Warning,
            "The wait on workflow collection {CollectionKey} ended (decided: {Decided}) after {FailedAttempts} failed "
                + "attempts to follow its event stream. The last: {LastFailure}",
            collectionKey,
            decided,
            events.FailedAttempts,
            events.LastFailure
        );
    }

    /// <summary>
    /// Decides one snapshot of the collection: the result once the anchored chain has settled, a parked result once
    /// it is parked with its process state committed, otherwise <see langword="null"/> to keep waiting. Heads that
    /// all completed decide the wait by themselves; anything else is decided from the collection's workflows.
    /// </summary>
    private async Task<ProcessNextWorkflowResult?> TryCompleteWait(
        Instance instance,
        string collectionKey,
        Guid sinceWorkflowId,
        WorkflowCollectionDetailResponse collection,
        bool creatingInstance,
        CancellationToken cancellationToken
    )
    {
        if (collection.Heads.Count == 0)
        {
            return null;
        }

        if (!collection.Heads.Any(IsActiveCollectionHeadStatus))
        {
            if (collection.Heads.All(head => head.Status == PersistentItemStatus.Completed))
            {
                return await RefetchInstance(instance, failure: null, parked: false, cancellationToken);
            }

            // Listed after the heads, so a workflow that went active since, such as a resumed one, shows here
            IReadOnlyList<WorkflowStatusResponse> currentChain = ScopeToCurrentChain(
                await _workflowEngineClient.ListWorkflows(
                    GetNamespace(),
                    collectionKey: collectionKey,
                    cancellationToken: cancellationToken
                ),
                sinceWorkflowId
            );
            if (currentChain.Any(IsActiveWorkflowStatus))
            {
                return null;
            }

            WorkflowFailure? workflowFailure = BuildWorkflowFailure(currentChain);
            ProcessNextWorkflowResult settled = await RefetchInstance(
                instance,
                workflowFailure is null
                    ? null
                    : new ProcessNextWorkflowFailure(workflowFailure, HasCommittedProcessState(currentChain)),
                parked: false,
                cancellationToken
            );
            return
                creatingInstance && workflowFailure is not null && IsCreationUnfinished(currentChain, sinceWorkflowId)
                ? settled with
                {
                    UnfinishedCreationWorkflowId = sinceWorkflowId,
                }
                : settled;
        }

        if (collection.Heads.Where(IsActiveCollectionHeadStatus).All(IsParkedCollectionHeadStatus))
        {
            // Parked (deferring task, or a Held receiver) may last its whole budget; holding the request would
            // misreport a designed wait as a timeout. Both are post-commit by construction, so the ordinary
            // success shape applies and the read-path annotation takes over. The heads alone cannot tell: a receive
            // workflow is Held from its enqueue, and heads the chain while the segment before it still runs.
            IReadOnlyList<WorkflowStatusResponse> currentChain = ScopeToCurrentChain(
                await _workflowEngineClient.ListWorkflows(
                    GetNamespace(),
                    collectionKey: collectionKey,
                    cancellationToken: cancellationToken
                ),
                sinceWorkflowId
            );

            List<WorkflowStatusResponse> activeWorkflows = currentChain.Where(IsActiveWorkflowStatus).ToList();
            bool anchoredChainParked = activeWorkflows.Count > 0 && activeWorkflows.TrueForAll(IsParkedWorkflowStatus);

            // The committed-state guard is defensive: should a pre-commit step ever learn to
            // defer, fall through to the ordinary wait (and its timeout) rather than returning a
            // process state that does not exist yet.
            if (anchoredChainParked && HasCommittedProcessState(currentChain))
            {
                return await RefetchInstance(instance, failure: null, parked: true, cancellationToken);
            }
        }

        return null;
    }

    private async Task<ProcessNextWorkflowResult> RefetchInstance(
        Instance instance,
        ProcessNextWorkflowFailure? failure,
        bool parked,
        CancellationToken cancellationToken
    )
    {
        InstanceWithStorageMetadata freshInstance = await _instanceClient.GetInstanceWithStorageMetadata(
            instance,
            cancellationToken: cancellationToken
        );
        return new ProcessNextWorkflowResult(freshInstance.Instance, freshInstance.Metadata, failure, parked);
    }

    /// <summary>
    /// The result of a wait that ended without a deciding snapshot. A chain that settled after the last snapshot is
    /// reported as settled, so that a caller is not told to wait for a workflow that has already failed.
    /// </summary>
    private async Task<ProcessNextWorkflowResult> CreateTimeoutResult(
        Instance instance,
        string collectionKey,
        Guid sinceWorkflowId,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyList<WorkflowStatusResponse> currentChain = ScopeToCurrentChain(
            await _workflowEngineClient.ListWorkflows(
                GetNamespace(),
                collectionKey: collectionKey,
                cancellationToken: cancellationToken
            ),
            sinceWorkflowId
        );
        if (currentChain.Count > 0 && !currentChain.Any(IsActiveWorkflowStatus))
        {
            return await RefetchInstance(
                instance,
                BuildWorkflowFailure(currentChain) is { } workflowFailure
                    ? new ProcessNextWorkflowFailure(workflowFailure, HasCommittedProcessState(currentChain))
                    : null,
                parked: false,
                cancellationToken
            );
        }

        InstanceWithStorageMetadata freshInstance = await _instanceClient.GetInstanceWithStorageMetadata(
            instance,
            cancellationToken: cancellationToken
        );
        return new ProcessNextWorkflowResult(
            freshInstance.Instance,
            freshInstance.Metadata,
            new ProcessNextWorkflowFailure(
                new WorkflowFailure { Kind = WorkflowFailureKind.Timeout },
                HasCommittedProcessState(currentChain)
            )
        );
    }

    /// <summary>
    /// Gives up a creation that the wait for it ended on: the timeout result, or <see langword="null"/> when the
    /// instance is created. A chain that cannot be read counts as unfinished, since the abort that follows reads the
    /// workflow again and keeps an instance that turns out to be created.
    /// </summary>
    private async Task<ProcessNextWorkflowResult?> TryGiveUpCreation(
        Instance instance,
        string collectionKey,
        Guid creationWorkflowId,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyList<WorkflowStatusResponse> currentChain;
        try
        {
            currentChain = ScopeToCurrentChain(
                await _workflowEngineClient.ListWorkflows(
                    GetNamespace(),
                    collectionKey: collectionKey,
                    cancellationToken: cancellationToken
                ),
                creationWorkflowId
            );
        }
        catch (Exception exception) when (IsTransientReadFailure(exception, cancellationToken))
        {
            _logger.LogWarning(
                exception,
                "The workflows of collection {CollectionKey} could not be read when the wait for the instance to be "
                    + "created ended.",
                collectionKey
            );
            currentChain = [];
        }

        if (!IsCreationUnfinished(currentChain, creationWorkflowId))
        {
            return null;
        }

        WorkflowStatusResponse? creationWorkflow = currentChain.FirstOrDefault(workflow =>
            workflow.DatabaseId == creationWorkflowId
        );
        StepStatusResponse? reachedStep = FirstUnfinishedStep(creationWorkflow);
        // A chain that failed after the last snapshot is reported as failed. Otherwise the failure names the step
        // the workflow had reached and that step's last error, since a step that is still being retried is the
        // usual reason
        WorkflowFailure workflowFailure =
            currentChain.Count > 0
            && !currentChain.Any(IsActiveWorkflowStatus)
            && BuildWorkflowFailure(currentChain) is { } settledFailure
                ? settledFailure
                : new WorkflowFailure
                {
                    Kind = WorkflowFailureKind.Timeout,
                    WorkflowId = creationWorkflowId,
                    WorkflowOperationId = creationWorkflow?.OperationId,
                    StepOperationId = reachedStep?.OperationId,
                    CommandType = reachedStep?.Command.Type,
                    RetryCount = reachedStep?.RetryCount,
                    LastError = ToWorkflowFailureError(reachedStep?.ErrorHistory?.LastOrDefault()),
                };
        var failure = new ProcessNextWorkflowFailure(workflowFailure, HasCommittedProcessState(currentChain));

        ProcessNextWorkflowResult result;
        try
        {
            result = await RefetchInstance(instance, failure, parked: false, cancellationToken);
        }
        catch (Exception exception) when (IsTransientReadFailure(exception, cancellationToken))
        {
            // The abort reads the instance itself, so the one the wait started with is enough to name it
            result = new ProcessNextWorkflowResult(instance, StorageVersionMetadata.Empty, failure);
        }

        return result with
        {
            UnfinishedCreationWorkflowId = creationWorkflowId,
        };
    }

    /// <summary>
    /// Whether the workflow that creates an instance has not created it yet.
    /// </summary>
    internal static bool IsCreationUnfinished(
        IReadOnlyList<WorkflowStatusResponse> currentChain,
        Guid creationWorkflowId
    )
    {
        WorkflowStatusResponse? creationWorkflow = currentChain.FirstOrDefault(workflow =>
            workflow.DatabaseId == creationWorkflowId
        );
        return creationWorkflow is null || !HasCreatedInstance(creationWorkflow);
    }

    /// <summary>
    /// Whether the workflow that creates an instance has created it. The instance exists once the workflow has
    /// released it, which leaves only the step that enqueues the auxiliary workflows. When a service task is the
    /// first task, the instance exists once that task has started. What is left then is the enqueue of the auxiliary
    /// workflows and the task's own steps. The enqueue counts as left also when it has failed or was cut off, since
    /// the engine may have taken the auxiliary workflows without the step getting the answer.
    /// </summary>
    internal static bool HasCreatedInstance(WorkflowStatusResponse creationWorkflow)
    {
        if (
            creationWorkflow.OverallStatus == PersistentItemStatus.Completed
            || creationWorkflow.Steps.Any(step =>
                step.OperationId == ReleaseProcessingStatus.Key && step.Status == PersistentItemStatus.Completed
            )
        )
        {
            return true;
        }

        return FirstUnfinishedStep(creationWorkflow) is { } reachedStep
            && (reachedStep.OperationId == EnqueueAuxiliaryWorkflows.Key || IsServiceTaskStep(reachedStep));
    }

    private static bool IsTransientReadFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception
            is HttpRequestException
                {
                    StatusCode: null
                        or >= HttpStatusCode.InternalServerError
                        or HttpStatusCode.RequestTimeout
                        or HttpStatusCode.TooManyRequests
                }
                or PlatformHttpException { StatusCode: >= HttpStatusCode.InternalServerError }
                or OperationCanceledException;

    private static StepStatusResponse? FirstUnfinishedStep(WorkflowStatusResponse? workflow) =>
        workflow
            ?.Steps.OrderBy(step => step.ProcessingOrder)
            .FirstOrDefault(step => step.Status != PersistentItemStatus.Completed);

    private static bool IsServiceTaskStep(StepStatusResponse step) =>
        step.OperationId.StartsWith($"{ExecuteServiceTask.Key}:", StringComparison.Ordinal)
        || step.OperationId.StartsWith($"{MintMailbox.Key}:", StringComparison.Ordinal);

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
    /// and commits no transition of its own. Told by its steps, not by its operation ID, which is a display name.
    /// </summary>
    private static bool IsServiceTaskSuccessor(WorkflowStatusResponse workflow) =>
        workflow.Steps.Any(step => step.OperationId.StartsWith($"{ExecuteServiceTask.Key}:", StringComparison.Ordinal))
        && !workflow.Steps.Any(IsCommitStep);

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
