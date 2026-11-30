using System.Net;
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
    /// The workflow is stopped and the instance is deleted.
    /// </summary>
    Deleted,

    /// <summary>
    /// The workflow is stopped, but the instance could not be deleted.
    /// </summary>
    NotDeleted,

    /// <summary>
    /// The workflow could not be stopped, so the instance was left alone.
    /// </summary>
    NotStopped,

    /// <summary>
    /// The workflow completed before it could be stopped, so the instance is created after all.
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

    private static readonly IReadOnlyDictionary<string, StorageInstanceMutationContent> _noContentParts =
        new Dictionary<string, StorageInstanceMutationContent>();

    // Mutable so tests can shrink the window; production always runs the default.
    internal int WorkflowStopTimeoutMs = 10_000;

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

        if (workflow is null || IsActive(workflow))
        {
            _logger.LogError(
                "Workflow {WorkflowId} that creates instance {InstanceId} is unknown to the engine or did not stop in time. The instance is kept.",
                workflowId,
                instance.Id
            );
            return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotStopped);
        }

        if (workflow.OverallStatus == PersistentItemStatus.Completed)
        {
            InstanceWithStorageMetadata created = await _instanceClient.GetInstanceWithStorageMetadata(
                instance,
                cancellationToken: cancellationToken
            );
            return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Created, created.Instance);
        }

        if (!await TryDeleteInstance(instance, cancellationToken))
        {
            return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.NotDeleted);
        }

        await TryAbandonWorkflow(instance, workflowId, cancellationToken);
        return new InstanceCreationAbortResult(InstanceCreationAbortOutcome.Deleted);
    }

    /// <summary>
    /// Cancels the workflow when it is still active, and waits for the cancellation to land. Returns the workflow as
    /// the engine last reported it, which is still active when the wait ran out, or <see langword="null"/> when the
    /// engine does not know it.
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
    /// Hard-deletes the instance as the caller of the request, fenced on the versions Storage holds now. A callback
    /// that was in flight when the workflow stopped may still write, which moves the versions, so a refused delete
    /// is tried again from a fresh read.
    /// </summary>
    private async Task<bool> TryDeleteInstance(Instance instance, CancellationToken cancellationToken)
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
                var mutation = new StorageInstanceMutationRequest
                {
                    ExpectedProcessStatus = current.Instance.Process?.Status ?? ProcessStatus.Idle,
                    DeleteInstance = new StorageInstanceMutationDeleteInstance { Hard = true },
                };
                await _mutationClient.CommitInstanceMutationWithStorageMetadata(
                    instanceIdentifier.InstanceOwnerPartyId,
                    instanceIdentifier.InstanceGuid,
                    mutation,
                    _noContentParts,
                    authenticationMethod: null,
                    new StorageWritePreconditions(
                        ProcessStateVersion: current.Metadata.ProcessStateVersion,
                        InstanceVersion: current.Metadata.InstanceVersion,
                        IdempotencyKey: Guid.NewGuid().ToString()
                    ),
                    cancellationToken
                );
                return true;
            }
            catch (PlatformHttpException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
            {
                return true;
            }
            catch (PlatformHttpException exception)
                when (exception.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict
                    && attempt < MaxDeleteAttempts
                )
            {
                continue;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(
                    exception,
                    "Could not delete instance {InstanceId} after its creation was aborted. Manual cleanup might be required.",
                    instance.Id
                );
                return false;
            }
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
                "Could not abandon workflow {WorkflowId} after instance {InstanceId} was deleted. It stays as a failed workflow of an instance that no longer exists.",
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
