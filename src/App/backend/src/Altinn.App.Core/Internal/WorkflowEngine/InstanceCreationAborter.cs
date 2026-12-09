using System.Net;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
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
    /// The workflow is stopped or told to stop, but the instance could not be deleted.
    /// </summary>
    NotDeleted,

    /// <summary>
    /// The engine could not be told to stop the workflow, so the instance was left alone.
    /// </summary>
    NotStopped,

    /// <summary>
    /// The workflow released the instance before it could be stopped, so the instance is created after all.
    /// </summary>
    Created,
}

/// <param name="Outcome">What became of the instance.</param>
/// <param name="CreatedInstance">The instance, when the outcome is <see cref="InstanceCreationAbortOutcome.Created"/>.</param>
internal sealed record InstanceCreationAbortResult(
    InstanceCreationAbortOutcome Outcome,
    Instance? CreatedInstance = null
);

/// <summary>
/// Gives up an instance whose creation did not finish: stops the workflow that creates it, deletes the instance and
/// writes the workflow off, so that the caller can create the instance again.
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
    private readonly AppIdentifier _appIdentifier;
    private readonly ILogger<InstanceCreationAborter> _logger;
    private readonly TimeProvider _timeProvider;

    public InstanceCreationAborter(
        IWorkflowEngineClient workflowEngineClient,
        IInstanceClientWithStorageMetadata instanceClient,
        IInstanceMutationClient mutationClient,
        AppIdentifier appIdentifier,
        ILogger<InstanceCreationAborter> logger,
        TimeProvider? timeProvider = null
    )
    {
        _workflowEngineClient = workflowEngineClient;
        _instanceClient = instanceClient;
        _mutationClient = mutationClient;
        _appIdentifier = appIdentifier;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <param name="instance">The instance that was being created.</param>
    /// <param name="workflowId">The workflow that creates it.</param>
    /// <param name="cancellationToken">Cancels the abort.</param>
    public async Task<InstanceCreationAbortResult> Abort(
        Instance instance,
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

        InstanceCreationAbortResult result = await DeleteInstance(instance, workflow, cancellationToken);
        if (result.Outcome == InstanceCreationAbortOutcome.Deleted)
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

        long startedAt = _timeProvider.GetTimestamp();
        while (true)
        {
            workflow = await _workflowEngineClient.GetWorkflow(ns, workflowId, cancellationToken);
            if (
                workflow is null
                || !IsActive(workflow)
                || _timeProvider.GetElapsedTime(startedAt) >= TimeSpan.FromMilliseconds(WorkflowStopTimeoutMs)
            )
            {
                return workflow;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(WorkflowStopPollingDelayMs), _timeProvider, cancellationToken);
        }
    }

    /// <summary>
    /// Hard-deletes the instance, fenced on the versions Storage holds now. The engine has accepted the cancellation
    /// by now, but a queued workflow is canceled only when the engine reaches it, and a callback in flight may still
    /// write. The fence covers both: Storage refuses the delete when the workflow has written to the instance or
    /// released it since the read, and the delete is then tried again from a fresh read. An instance the workflow
    /// holds is deleted as the service owner, which Storage requires. One it never claimed is deleted as the caller.
    /// A delete that Storage did not answer may still have been applied, so it is also tried again from a fresh read,
    /// which shows whether the instance is gone.
    /// </summary>
    private async Task<InstanceCreationAbortResult> DeleteInstance(
        Instance instance,
        WorkflowStatusResponse workflow,
        CancellationToken cancellationToken
    )
    {
        InstanceIdentifier instanceIdentifier = new(instance);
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
                    return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Deleted);
                }

                // Read after the instance, so that a workflow that has not created the instance here had not
                // released the instance that was just read.
                WorkflowStatusResponse latest =
                    await _workflowEngineClient.GetWorkflow(GetNamespace(), workflow.DatabaseId, cancellationToken)
                    ?? workflow;
                if (WorkflowEngineService.HasCreatedInstance(latest))
                {
                    await TryResumeStoppedWorkflow(instance, latest, cancellationToken);
                    InstanceWithStorageMetadata created = await _instanceClient.GetInstanceWithStorageMetadata(
                        instance,
                        cancellationToken: cancellationToken
                    );
                    return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Created, created.Instance);
                }

                if (IsActive(latest) && !IsActive(workflow))
                {
                    // Someone resumed the workflow after it had stopped. The creation is still given up, so the
                    // workflow is stopped again, and the instance is read again after that.
                    workflow = await StopWorkflow(workflow.DatabaseId, cancellationToken) ?? latest;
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
                var mutation = new StorageInstanceMutationRequest
                {
                    ExpectedProcessStatus = processStatus,
                    DeleteInstance = new StorageInstanceMutationDeleteInstance { Hard = true },
                };
                await _mutationClient.CommitInstanceMutationWithStorageMetadata(
                    instanceIdentifier.InstanceOwnerPartyId,
                    instanceIdentifier.InstanceGuid,
                    mutation,
                    _noContentParts,
                    processStatus == ProcessStatus.Processing ? StorageAuthenticationMethod.ServiceOwner() : null,
                    new StorageWritePreconditions(
                        ProcessStateVersion: current.Metadata.ProcessStateVersion,
                        InstanceVersion: current.Metadata.InstanceVersion,
                        IdempotencyKey: Guid.NewGuid().ToString()
                    ),
                    cancellationToken
                );
                return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Deleted);
            }
            catch (PlatformHttpException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
            {
                return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Deleted);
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
                if (IsUnanswered(exception) && await IsDeleted(instance, cancellationToken))
                {
                    return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Deleted);
                }

                _logger.LogError(
                    exception,
                    "Could not delete instance {InstanceId} after its creation was aborted. Manual cleanup might be required.",
                    instance.Id
                );
                return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotDeleted);
            }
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
    /// Resumes a workflow that was stopped after it had created the instance, so that it runs what it has left:
    /// the step that enqueues the auxiliary workflows, or the service task that is the first task.
    /// </summary>
    private async Task TryResumeStoppedWorkflow(
        Instance instance,
        WorkflowStatusResponse workflow,
        CancellationToken cancellationToken
    )
    {
        if (workflow.OverallStatus == PersistentItemStatus.Completed)
        {
            return;
        }

        if (workflow.OverallStatus != PersistentItemStatus.Canceled)
        {
            _logger.LogWarning(
                "Workflow {WorkflowId} had created instance {InstanceId} when its creation was aborted, and is {Status}. If it was told to stop, it must be resumed to run its last steps.",
                workflow.DatabaseId,
                instance.Id,
                workflow.OverallStatus
            );
            return;
        }

        try
        {
            await _workflowEngineClient.ResumeWorkflow(
                GetNamespace(),
                workflow.DatabaseId,
                cancellationToken: cancellationToken
            );
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(
                exception,
                "Could not resume workflow {WorkflowId}, which was stopped after it had created instance {InstanceId}. It must be resumed to run its last steps.",
                workflow.DatabaseId,
                instance.Id
            );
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
                "Could not abandon workflow {WorkflowId} after instance {InstanceId} was deleted, which is expected when its cancellation has not landed yet. It stays as an unsuccessful workflow of an instance that no longer exists.",
                workflowId,
                instance.Id
            );
        }
    }

    private string GetNamespace() => $"{_appIdentifier.Org}/{_appIdentifier.App}";

    private static bool IsActive(WorkflowStatusResponse workflow) =>
        workflow.OverallStatus
            is PersistentItemStatus.Enqueued
                or PersistentItemStatus.Processing
                or PersistentItemStatus.Requeued
                or PersistentItemStatus.Waiting
                or PersistentItemStatus.Held;
}
