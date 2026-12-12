using System.Net;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// What became of an instance whose creation was aborted.
/// </summary>
internal enum InstanceCreationAbortOutcome
{
    /// <summary>
    /// The workflow is stopped or told to stop, and the instance is deleted.
    /// </summary>
    Deleted,

    /// <summary>
    /// The workflow is stopped or told to stop, but the instance is kept as it was: Storage did not take the
    /// delete, the instance could not be shown to be this workflow's to delete, or the caller may not delete it.
    /// </summary>
    NotDeleted,

    /// <summary>
    /// The workflow is stopped or told to stop and no longer holds the instance, but the instance is not deleted.
    /// It is left <c>idle</c> and half-created. Also when a release may have been applied and the instance could
    /// not be read afterwards.
    /// </summary>
    ReleasedButNotDeleted,

    /// <summary>
    /// The workflow is stopped or told to stop and never claimed the instance, which someone else has written to
    /// since the workflow was enqueued. The instance is kept, and the workflow can no longer claim it.
    /// </summary>
    ChangedByOthers,

    /// <summary>
    /// The engine could not be told to stop the workflow, so the instance was left alone.
    /// </summary>
    NotStopped,

    /// <summary>
    /// The workflow created the instance before it could be stopped, so the instance is created after all, and the
    /// workflow has completed or goes on.
    /// </summary>
    Created,

    /// <summary>
    /// The workflow created the instance, but has stopped before its last steps and could not be started again.
    /// </summary>
    CreatedButStopped,
}

/// <param name="Outcome">What became of the instance.</param>
/// <param name="CreatedInstance">
/// The instance, when the outcome is <see cref="InstanceCreationAbortOutcome.Created"/> or
/// <see cref="InstanceCreationAbortOutcome.CreatedButStopped"/>.
/// </param>
/// <param name="WorkflowKept">
/// Whether the workflow is left as it is although the instance is released: it is not known that the abort released
/// it, so the workflow may have steps left that it can run.
/// </param>
internal sealed record InstanceCreationAbortResult(
    InstanceCreationAbortOutcome Outcome,
    Instance? CreatedInstance = null,
    bool WorkflowKept = false
);

/// <summary>
/// Gives up an instance whose creation did not finish: stops the workflow that creates it, deletes the instance and
/// writes the workflow off, so that the caller can create the instance again. The instance is deleted as the caller,
/// who therefore needs the <c>delete</c> right.
/// </summary>
internal sealed class InstanceCreationAborter
{
    private const int WorkflowStopPollingDelayMs = 200;
    private const int MaxDeleteAttempts = 3;
    private const int DeleteRetryDelayMs = 200;

    private static readonly IReadOnlyDictionary<string, StorageInstanceMutationContent> _noContentParts =
        new Dictionary<string, StorageInstanceMutationContent>();

    // How long the abort waits for a cancellation to land before it deletes the instance anyway. Mutable so tests
    // can shrink the window; production always runs the default.
    internal int WorkflowStopTimeoutMs = 5_000;

    private readonly IWorkflowEngineClient _workflowEngineClient;
    private readonly IInstanceClientWithStorageMetadata _instanceClient;
    private readonly IInstanceMutationClient _mutationClient;
    private readonly IAuthorizationService _authorizationService;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly AppIdentifier _appIdentifier;
    private readonly ILogger<InstanceCreationAborter> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Telemetry? _telemetry;

    public InstanceCreationAborter(
        IWorkflowEngineClient workflowEngineClient,
        IInstanceClientWithStorageMetadata instanceClient,
        IInstanceMutationClient mutationClient,
        IAuthorizationService authorizationService,
        IHttpContextAccessor httpContextAccessor,
        AppIdentifier appIdentifier,
        ILogger<InstanceCreationAborter> logger,
        TimeProvider? timeProvider = null,
        Telemetry? telemetry = null
    )
    {
        _workflowEngineClient = workflowEngineClient;
        _instanceClient = instanceClient;
        _mutationClient = mutationClient;
        _authorizationService = authorizationService;
        _httpContextAccessor = httpContextAccessor;
        _appIdentifier = appIdentifier;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _telemetry = telemetry;
    }

    /// <param name="instance">The instance that was being created.</param>
    /// <param name="versionsAtEnqueue">
    /// The versions Storage held for the instance when its workflow was enqueued. An instance that is still at them
    /// has not been claimed.
    /// </param>
    /// <param name="workflowId">The workflow that creates it.</param>
    /// <param name="cancellationToken">Cancels the abort.</param>
    public async Task<InstanceCreationAbortResult> Abort(
        Instance instance,
        StorageVersionMetadata versionsAtEnqueue,
        Guid workflowId,
        CancellationToken cancellationToken
    )
    {
        WorkflowStatusResponse? workflow;
        try
        {
            workflow = await StopWorkflow(workflowId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(
                exception,
                "Could not stop workflow {WorkflowId} that creates instance {InstanceId}. The instance is kept.",
                workflowId,
                instance.Id
            );
            return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotStopped);
        }

        if (workflow is null)
        {
            _logger.LogError(
                "The engine does not know workflow {WorkflowId} that creates instance {InstanceId}. The instance is kept.",
                workflowId,
                instance.Id
            );
            return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotStopped);
        }

        InstanceCreationAbortResult result = await DeleteInstance(
            instance,
            versionsAtEnqueue,
            workflow,
            cancellationToken
        );
        if (
            result is
            {
                Outcome: InstanceCreationAbortOutcome.Deleted or InstanceCreationAbortOutcome.ReleasedButNotDeleted,
                WorkflowKept: false
            }
        )
        {
            await TryAbandonWorkflow(instance, workflowId, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// Cancels the workflow when it is still active, and gives the cancellation a moment to land. Returns the
    /// workflow as the engine last reported it, which is still active when the cancellation has not landed yet, or
    /// <see langword="null"/> when the engine does not know it.
    /// </summary>
    private async Task<WorkflowStatusResponse?> StopWorkflow(Guid workflowId, CancellationToken cancellationToken)
    {
        string ns = GetNamespace();
        WorkflowStatusResponse? workflow = await _workflowEngineClient.GetWorkflow(ns, workflowId, cancellationToken);
        if (workflow is null || !IsActive(workflow))
        {
            return workflow;
        }

        try
        {
            await _workflowEngineClient.CancelWorkflow(ns, workflowId, cancellationToken);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            // The workflow became terminal between the read and the cancel. The next read says how.
        }
        catch (Exception exception) when (IsUnanswered(exception) && !cancellationToken.IsCancellationRequested)
        {
            // The engine may have taken the cancellation without answering. A read says whether it did.
            WorkflowStatusResponse? latest = await _workflowEngineClient.GetWorkflow(ns, workflowId, cancellationToken);
            if (latest is null)
            {
                return null;
            }

            if (IsActive(latest) && latest.CancellationRequestedAt is null)
            {
                throw;
            }

            workflow = latest;
        }

        return await WaitUntilStopped(workflow, cancellationToken);
    }

    /// <summary>
    /// Waits for a workflow that is told to stop, for at most <see cref="WorkflowStopTimeoutMs"/>, and returns it as
    /// the engine last reported it. The engine has the cancellation by now, so a read that it does not answer, or
    /// not within the time that is left, is tried again instead of ending the abort.
    /// </summary>
    private async Task<WorkflowStatusResponse> WaitUntilStopped(
        WorkflowStatusResponse workflow,
        CancellationToken cancellationToken
    )
    {
        TimeSpan timeout = TimeSpan.FromMilliseconds(WorkflowStopTimeoutMs);
        TimeSpan pollingDelay = TimeSpan.FromMilliseconds(WorkflowStopPollingDelayMs);
        long startedAt = _timeProvider.GetTimestamp();
        while (true)
        {
            // A read gets the time that is left of the wait, and the last one a polling interval.
            TimeSpan remaining = timeout - _timeProvider.GetElapsedTime(startedAt);
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                workflow =
                    await _workflowEngineClient
                        .GetWorkflow(GetNamespace(), workflow.DatabaseId, reading.Token)
                        .WaitAsync(
                            remaining > pollingDelay ? remaining : pollingDelay,
                            _timeProvider,
                            cancellationToken
                        )
                    ?? workflow;
            }
            catch (Exception exception)
                when ((IsUnanswered(exception) || exception is TimeoutException)
                    && !cancellationToken.IsCancellationRequested
                )
            {
                await reading.CancelAsync();
                _logger.LogWarning(
                    exception,
                    "Could not read workflow {WorkflowId} while waiting for it to stop.",
                    workflow.DatabaseId
                );
            }

            TimeSpan left = timeout - _timeProvider.GetElapsedTime(startedAt);
            if (!IsActive(workflow) || left <= TimeSpan.Zero)
            {
                return workflow;
            }

            await Task.Delay(left < pollingDelay ? left : pollingDelay, _timeProvider, cancellationToken);
        }
    }

    /// <summary>
    /// Hard-deletes the instance when it is this workflow's to delete: either nothing has claimed it, which the
    /// versions it was enqueued with show, or this workflow has claimed it and still holds it. An instance that
    /// someone else has written to or holds is kept, and so is one the workflow has released, also when the engine
    /// never got the answer to the release.
    /// <para>
    /// Storage deletes only an instance that is <c>idle</c>, and as someone who may delete it. An instance the
    /// workflow holds is therefore first released, as the service owner, and then deleted as the caller. The two are
    /// separate writes: when the delete does not follow the release, the instance is left <c>idle</c> and
    /// half-created. The release is for that reason sent only when the caller may delete the instance.
    /// </para>
    /// <para>
    /// Both writes are fenced. The engine has accepted the cancellation by now, but a queued workflow is canceled
    /// only when the engine reaches it, and a callback in flight may still write. Storage refuses the release when
    /// the workflow has written to the instance since the read, and it is then tried again from a fresh read. The
    /// release raises the versions, so the workflow cannot write after it. The delete states the versions the
    /// release gave, so it deletes nothing that someone else has written to since. A delete that Storage did not
    /// answer may still have been applied, so it is tried again from a fresh read, which shows whether the instance
    /// is gone.
    /// </para>
    /// </summary>
    private async Task<InstanceCreationAbortResult> DeleteInstance(
        Instance instance,
        StorageVersionMetadata versionsAtEnqueue,
        WorkflowStatusResponse workflow,
        CancellationToken cancellationToken
    )
    {
        InstanceIdentifier instanceIdentifier = new(instance);
        StorageVersionMetadata? releasedAt = null;
        InstanceCreationAbortResult Kept() =>
            new(
                releasedAt is null
                    ? InstanceCreationAbortOutcome.NotDeleted
                    : InstanceCreationAbortOutcome.ReleasedButNotDeleted
            );

        // A delete that Storage took without answering shows only on a later read. It counts as the abort's own, like
        // one Storage answered. An instance that was gone before the abort sent a delete does not.
        bool deleteSent = false;
        InstanceCreationAbortResult Deleted()
        {
            if (deleteSent)
            {
                _telemetry?.InstanceDeleted(instance);
            }

            return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Deleted);
        }

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                InstanceWithStorageMetadata current = await _instanceClient.GetInstanceWithStorageMetadata(
                    instance,
                    cancellationToken: cancellationToken
                );
                if (current.Instance.Status?.IsHardDeleted == true)
                {
                    return Deleted();
                }

                if (releasedAt is not null)
                {
                    if (!IsAt(current.Metadata, releasedAt))
                    {
                        _logger.LogError(
                            "Instance {InstanceId} has changed since its creation was given up and it was released. It is left as it is, half-created.",
                            instance.Id
                        );
                        return Kept();
                    }

                    deleteSent = true;
                    await Delete(instanceIdentifier, releasedAt, cancellationToken);
                    return Deleted();
                }

                // Read after the instance, so that a workflow that has not created the instance here had not
                // released the instance that was just read.
                WorkflowStatusResponse latest =
                    await _workflowEngineClient.GetWorkflow(GetNamespace(), workflow.DatabaseId, cancellationToken)
                    ?? workflow;
                if (WorkflowEngineService.HasCreatedInstance(latest))
                {
                    return await KeepCreatedInstance(instance, latest, cancellationToken);
                }

                if (IsActive(latest) && !IsActive(workflow))
                {
                    // Someone resumed the workflow after it had stopped. The creation is still given up, so the
                    // workflow is stopped again, and the instance is read again after that.
                    workflow = await StopWorkflow(workflow.DatabaseId, cancellationToken) ?? latest;
                    if (WorkflowEngineService.HasCreatedInstance(workflow))
                    {
                        return await KeepCreatedInstance(instance, workflow, cancellationToken);
                    }

                    if (attempt < MaxDeleteAttempts)
                    {
                        continue;
                    }
                }
                else
                {
                    workflow = latest;
                }

                ProcessStatus processStatus = current.Instance.Process?.Status ?? ProcessStatus.Idle;
                bool claimed = HasClaimedInstance(workflow);
                if (processStatus != ProcessStatus.Processing && !IsAt(current.Metadata, versionsAtEnqueue))
                {
                    if (claimed)
                    {
                        // The release is in Storage, though the engine has no completed release step: the answer
                        // to the step was lost, or the cancellation cut it off.
                        return await KeepCreatedInstance(instance, workflow, cancellationToken);
                    }

                    _logger.LogError(
                        "Instance {InstanceId} has changed since workflow {WorkflowId} was enqueued to create it, and the workflow never claimed it. The instance is kept.",
                        instance.Id,
                        workflow.DatabaseId
                    );
                    return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.ChangedByOthers);
                }

                if (processStatus == ProcessStatus.Processing && !claimed)
                {
                    _logger.LogError(
                        "Instance {InstanceId} is held, but workflow {WorkflowId} that creates it has no completed step that claims it. The instance is kept.",
                        instance.Id,
                        workflow.DatabaseId
                    );
                    return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotDeleted);
                }

                if (processStatus == ProcessStatus.Processing && AnnouncesBeforeRelease(workflow))
                {
                    // Storage cannot refuse this delete: a resume of the workflow can reach the enqueue of the
                    // auxiliary workflows without a write to the instance.
                    _logger.LogError(
                        "Workflow {WorkflowId} that creates instance {InstanceId} holds the instance, and enqueues its auxiliary workflows before it releases it. The instance is kept.",
                        workflow.DatabaseId,
                        instance.Id
                    );
                    return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotDeleted);
                }

                StorageVersionMetadata deleteAt = current.Metadata;
                if (processStatus == ProcessStatus.Processing)
                {
                    if (!await CallerMayDelete(current.Instance, cancellationToken))
                    {
                        _logger.LogError(
                            "The caller may not delete instance {InstanceId}, which workflow {WorkflowId} holds. The instance is kept.",
                            instance.Id,
                            workflow.DatabaseId
                        );
                        return Kept();
                    }

                    releasedAt = await Release(instanceIdentifier, current, cancellationToken);
                    if (releasedAt is null)
                    {
                        return await AfterUnknownRelease(instance, workflow, cancellationToken);
                    }

                    deleteAt = releasedAt;
                }

                deleteSent = true;
                await Delete(instanceIdentifier, deleteAt, cancellationToken);
                return Deleted();
            }
            catch (PlatformHttpException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
            {
                // Storage answers a write with 404 also when it is something else than the instance it does not find.
                return await IsDeleted(instance, cancellationToken) ? Deleted() : Kept();
            }
            catch (PlatformHttpException exception)
                when (exception.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict
                    && attempt < MaxDeleteAttempts
                )
            {
                continue;
            }
            catch (Exception exception)
                when (IsUnanswered(exception)
                    && attempt < MaxDeleteAttempts
                    && !cancellationToken.IsCancellationRequested
                )
            {
                await Task.Delay(TimeSpan.FromMilliseconds(DeleteRetryDelayMs), _timeProvider, cancellationToken);
                continue;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                if (
                    (IsUnanswered(exception) || exception is Newtonsoft.Json.JsonException)
                    && await IsDeleted(instance, cancellationToken)
                )
                {
                    return Deleted();
                }

                _logger.LogError(
                    WithoutResponseBody(exception),
                    "Could not delete instance {InstanceId} after its creation was aborted. Storage answered {StatusCode}. Manual cleanup might be required.",
                    instance.Id,
                    StorageStatusOf(exception)
                );
                return Kept();
            }
        }
    }

    /// <summary>
    /// Whether the caller has the rights Storage asks for on the delete: <c>write</c>, as for every save, and
    /// <c>delete</c>.
    /// </summary>
    private async Task<bool> CallerMayDelete(Instance instance, CancellationToken cancellationToken)
    {
        if (_httpContextAccessor.HttpContext?.User is not { } caller)
        {
            return false;
        }

        InstanceIdentifier instanceIdentifier = new(instance);
        string? taskId = instance.Process?.CurrentTask?.ElementId;
        foreach (string action in (string[])["write", "delete"])
        {
            if (
                !await _authorizationService.AuthorizeAction(
                    _appIdentifier,
                    instanceIdentifier,
                    caller,
                    action,
                    taskId,
                    cancellationToken
                )
            )
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Releases an instance that its workflow holds, as the workflow's own release step does, and returns the
    /// versions Storage then holds. A release that Storage does not answer is sent again under the same idempotency
    /// key, which Storage answers with the first one's result. Returns <see langword="null"/> when that leaves open
    /// whether the instance is released, or at which versions: Storage never answered, it refused the release when
    /// it was sent again, as it does when someone has written to the instance after the first one was applied, or
    /// its answer to a release it took could not be read.
    /// </summary>
    private async Task<StorageVersionMetadata?> Release(
        InstanceIdentifier instanceIdentifier,
        InstanceWithStorageMetadata held,
        CancellationToken cancellationToken
    )
    {
        ProcessState state = held.Instance.Process.Copy();
        state.Status = ProcessStatus.Idle;
        var release = new StorageInstanceMutationRequest
        {
            ExpectedProcessStatus = ProcessStatus.Processing,
            ProcessState = new StorageInstanceMutationProcessStateUpdate { State = state, Events = [] },
        };
        var preconditions = new StorageWritePreconditions(
            ProcessStateVersion: held.Metadata.ProcessStateVersion,
            InstanceVersion: held.Metadata.InstanceVersion,
            IdempotencyKey: Guid.NewGuid().ToString()
        );
        bool unanswered = false;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                InstanceMutationWithStorageMetadata released =
                    await _mutationClient.CommitInstanceMutationWithStorageMetadata(
                        instanceIdentifier.InstanceOwnerPartyId,
                        instanceIdentifier.InstanceGuid,
                        release,
                        _noContentParts,
                        StorageAuthenticationMethod.ServiceOwner(),
                        preconditions,
                        cancellationToken
                    );
                return released.Metadata;
            }
            catch (PlatformHttpException exception)
                when (unanswered && exception.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict
                )
            {
                _logger.LogError(
                    "Storage refused the release of instance {InstanceId} with {StatusCode} when it was sent again after an attempt it did not answer. The first attempt may have been applied.",
                    held.Instance.Id,
                    exception.StatusCode
                );
                return null;
            }
            catch (Newtonsoft.Json.JsonException)
            {
                _logger.LogError(
                    "Storage took the release of instance {InstanceId}, but its answer could not be read.",
                    held.Instance.Id
                );
                return null;
            }
            catch (Exception exception) when (IsUnanswered(exception) && !cancellationToken.IsCancellationRequested)
            {
                unanswered = true;
                if (attempt == MaxDeleteAttempts)
                {
                    _logger.LogError(
                        WithoutResponseBody(exception),
                        "Storage did not answer the release of instance {InstanceId}, whose creation was given up. Storage answered {StatusCode}.",
                        held.Instance.Id,
                        StorageStatusOf(exception)
                    );
                    return null;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(DeleteRetryDelayMs), _timeProvider, cancellationToken);
            }
        }
    }

    private async Task Delete(
        InstanceIdentifier instanceIdentifier,
        StorageVersionMetadata versions,
        CancellationToken cancellationToken
    )
    {
        var mutation = new StorageInstanceMutationRequest
        {
            ExpectedProcessStatus = ProcessStatus.Idle,
            DeleteInstance = new StorageInstanceMutationDeleteInstance { Hard = true },
        };
        await _mutationClient.CommitInstanceMutationWithStorageMetadata(
            instanceIdentifier.InstanceOwnerPartyId,
            instanceIdentifier.InstanceGuid,
            mutation,
            _noContentParts,
            authenticationMethod: null,
            new StorageWritePreconditions(
                ProcessStateVersion: versions.ProcessStateVersion,
                InstanceVersion: versions.InstanceVersion,
                IdempotencyKey: Guid.NewGuid().ToString()
            ),
            cancellationToken
        );
    }

    /// <summary>
    /// What became of an instance whose release may or may not have been applied. An instance that is no longer held
    /// was released by the abort or by the workflow's own release step, and Storage does not say which. The engine
    /// does when that step has completed: the workflow then created the instance. Otherwise the instance is
    /// reported as released, and the workflow is kept, since it has steps left if the release was its own. An
    /// instance that cannot be read is reported the same way, since it may be released.
    /// </summary>
    private async Task<InstanceCreationAbortResult> AfterUnknownRelease(
        Instance instance,
        WorkflowStatusResponse workflow,
        CancellationToken cancellationToken
    )
    {
        bool? held = await IsHeld(instance, cancellationToken);
        if (held is true)
        {
            return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotDeleted);
        }

        if (held is null)
        {
            _logger.LogError(
                "Instance {InstanceId} could not be read after a release that may have been applied. The instance and workflow {WorkflowId} are left as they are.",
                instance.Id,
                workflow.DatabaseId
            );
            return new InstanceCreationAbortResult(
                InstanceCreationAbortOutcome.ReleasedButNotDeleted,
                WorkflowKept: true
            );
        }

        WorkflowStatusResponse? latest = null;
        try
        {
            latest = await _workflowEngineClient.GetWorkflow(GetNamespace(), workflow.DatabaseId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                exception,
                "Could not read workflow {WorkflowId} to see whether it released instance {InstanceId} itself.",
                workflow.DatabaseId,
                instance.Id
            );
        }

        if (latest is not null && WorkflowEngineService.HasCreatedInstance(latest))
        {
            return await KeepCreatedInstance(instance, latest, cancellationToken);
        }

        _logger.LogError(
            "Instance {InstanceId} is no longer held, and it is not known whether the abort or workflow {WorkflowId} released it. The instance and the workflow are left as they are.",
            instance.Id,
            workflow.DatabaseId
        );
        return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.ReleasedButNotDeleted, WorkflowKept: true);
    }

    /// <summary>
    /// Whether the instance is <c>processing</c>, or <see langword="null"/> when it could not be read.
    /// </summary>
    private async Task<bool?> IsHeld(Instance instance, CancellationToken cancellationToken)
    {
        try
        {
            InstanceWithStorageMetadata current = await _instanceClient.GetInstanceWithStorageMetadata(
                instance,
                cancellationToken: cancellationToken
            );
            return current.Instance.Process?.Status == ProcessStatus.Processing;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<bool> IsDeleted(Instance instance, CancellationToken cancellationToken)
    {
        try
        {
            InstanceWithStorageMetadata current = await _instanceClient.GetInstanceWithStorageMetadata(
                instance,
                cancellationToken: cancellationToken
            );
            return current.Instance.Status?.IsHardDeleted == true;
        }
        catch (PlatformHttpException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// The exception to log for a call to Storage that failed. The message of a
    /// <see cref="PlatformHttpException"/> holds Storage's response body, and that of a deserialization failure may
    /// hold parts of it. A response body does not go in a log, so such an exception is left out, and
    /// <see cref="StorageStatusOf"/> gives the status code instead.
    /// </summary>
    private static Exception? WithoutResponseBody(Exception exception) =>
        exception is PlatformHttpException or Newtonsoft.Json.JsonException ? null : exception;

    private static HttpStatusCode? StorageStatusOf(Exception exception) =>
        (exception as PlatformHttpException)?.StatusCode;

    /// <summary>
    /// Whether a call failed in a way that leaves open if the other side carried it out.
    /// </summary>
    private static bool IsUnanswered(Exception exception) =>
        exception
            is PlatformHttpException
                {
                    StatusCode: >= HttpStatusCode.InternalServerError
                        or HttpStatusCode.RequestTimeout
                        or HttpStatusCode.TooManyRequests
                }
                or HttpRequestException
                {
                    StatusCode: null
                        or >= HttpStatusCode.InternalServerError
                        or HttpStatusCode.RequestTimeout
                        or HttpStatusCode.TooManyRequests
                }
                or OperationCanceledException;

    /// <summary>
    /// Keeps an instance that its workflow has created, and sees to it that the workflow goes on with what it has
    /// left: the step that enqueues the auxiliary workflows, or the service task that is the first task. A
    /// cancellation that has not landed yet would stop the workflow short of that, and the engine resumes only a
    /// workflow that has stopped, so a pending cancellation is waited for first.
    /// </summary>
    private async Task<InstanceCreationAbortResult> KeepCreatedInstance(
        Instance instance,
        WorkflowStatusResponse workflow,
        CancellationToken cancellationToken
    )
    {
        if (IsActive(workflow) && workflow.CancellationRequestedAt is not null)
        {
            workflow = await WaitUntilStopped(workflow, cancellationToken);
        }

        bool goesOn =
            GoesOn(workflow)
            || (
                workflow.OverallStatus == PersistentItemStatus.Canceled
                && await TryResumeWorkflow(instance, workflow, cancellationToken)
            );
        if (!goesOn)
        {
            _logger.LogError(
                "Workflow {WorkflowId} created instance {InstanceId}, but is {Status} and does not go on. It must be resumed to run its last steps.",
                workflow.DatabaseId,
                instance.Id,
                workflow.OverallStatus
            );
        }

        InstanceWithStorageMetadata created = await _instanceClient.GetInstanceWithStorageMetadata(
            instance,
            cancellationToken: cancellationToken
        );
        return new InstanceCreationAbortResult(
            goesOn ? InstanceCreationAbortOutcome.Created : InstanceCreationAbortOutcome.CreatedButStopped,
            created.Instance
        );
    }

    private async Task<bool> TryResumeWorkflow(
        Instance instance,
        WorkflowStatusResponse workflow,
        CancellationToken cancellationToken
    )
    {
        try
        {
            try
            {
                await _workflowEngineClient.ResumeWorkflow(
                    GetNamespace(),
                    workflow.DatabaseId,
                    cancellationToken: cancellationToken
                );
                return true;
            }
            catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
            {
                // The workflow is no longer stopped: someone else resumed it. The next read says whether it goes on.
                WorkflowStatusResponse? latest = await _workflowEngineClient.GetWorkflow(
                    GetNamespace(),
                    workflow.DatabaseId,
                    cancellationToken
                );
                if (latest is not null && GoesOn(latest))
                {
                    return true;
                }

                throw;
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(
                exception,
                "Could not resume workflow {WorkflowId}, which was stopped after it had created instance {InstanceId}.",
                workflow.DatabaseId,
                instance.Id
            );
            return false;
        }
    }

    private async Task TryAbandonWorkflow(Instance instance, Guid workflowId, CancellationToken cancellationToken)
    {
        try
        {
            await _workflowEngineClient.AbandonWorkflow(GetNamespace(), workflowId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                exception,
                "Could not abandon workflow {WorkflowId} after the creation of instance {InstanceId} was given up, which is expected when its cancellation has not landed yet. It stays as an unsuccessful workflow until it is abandoned.",
                workflowId,
                instance.Id
            );
        }
    }

    private string GetNamespace() => $"{_appIdentifier.Org}/{_appIdentifier.App}";

    /// <summary>
    /// Whether the workflow has completed or runs without having been told to stop.
    /// </summary>
    private static bool GoesOn(WorkflowStatusResponse workflow) =>
        workflow.OverallStatus == PersistentItemStatus.Completed
        || (IsActive(workflow) && workflow.CancellationRequestedAt is null);

    private static bool IsAt(StorageVersionMetadata current, StorageVersionMetadata expected) =>
        current.InstanceVersion is { } instanceVersion
        && current.ProcessStateVersion is { } processStateVersion
        && instanceVersion == expected.InstanceVersion
        && processStateVersion == expected.ProcessStateVersion;

    private static bool HasClaimedInstance(WorkflowStatusResponse workflow) =>
        workflow.Steps.Any(step =>
            step.OperationId == ProcessingStatusAcquirer.Key && step.Status == PersistentItemStatus.Completed
        );

    /// <summary>
    /// Whether the workflow enqueues its auxiliary workflows while it still holds the instance, as it does when a
    /// service task is the first task. The enqueue writes nothing to the instance, so the versions a delete is
    /// fenced on do not show it.
    /// </summary>
    private static bool AnnouncesBeforeRelease(WorkflowStatusResponse workflow) =>
        workflow.Steps.Any(step => step.OperationId == EnqueueAuxiliaryWorkflows.Key)
        && !workflow.Steps.Any(step => step.OperationId == ReleaseProcessingStatus.Key);

    private static bool IsActive(WorkflowStatusResponse workflow) =>
        workflow.OverallStatus
            is PersistentItemStatus.Enqueued
                or PersistentItemStatus.Processing
                or PersistentItemStatus.Requeued
                or PersistentItemStatus.Waiting
                or PersistentItemStatus.Held;
}
