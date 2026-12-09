using System.Text.Json;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Result;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// What the acquire of process/next's transition commits with its claim.
/// </summary>
/// <param name="Prepared">The mutation the request prepared in Storage, or null when it had no changes.</param>
/// <param name="RequestFinalizedTask">Whether the request made the ending task's form data final.</param>
internal sealed record TransitionCommit(PreparedMutationCommit? Prepared, bool RequestFinalizedTask);

/// <summary>
/// A mutation the request prepared in Storage, which the acquire commits with its claim until the deadline.
/// </summary>
/// <param name="MutationId">The prepared mutation's id.</param>
/// <param name="Deadline">When the acquire gives up, so the request can still answer that nothing changed.</param>
internal sealed record PreparedMutationCommit(Guid MutationId, DateTimeOffset Deadline);

/// <summary>
/// Claims processing ownership and enqueues the transition from the workflow's signed snapshot.
/// </summary>
internal sealed class ProcessingStatusAcquirer
{
    internal const string Key = "AcquireProcessingStatus";

    /// <summary>
    /// How long after it is enqueued the acquire of a prepared transition commits. The request waits for it, and Storage
    /// keeps a prepared mutation for two minutes after the prepare.
    /// </summary>
    internal static readonly TimeSpan CommitWindow = TimeSpan.FromSeconds(25);

    /// <summary>
    /// The retries of the acquire of a prepared transition: soon, since the request waits, and no longer than Storage
    /// keeps a prepared mutation.
    /// </summary>
    internal static readonly ProcessStepOptions StepOptions = new()
    {
        RetryStrategy = ProcessStepRetryStrategy.Exponential(
            TimeSpan.FromMilliseconds(500),
            maxDelay: TimeSpan.FromSeconds(5),
            maxDuration: TimeSpan.FromMinutes(2)
        ),
    };

    private static readonly ProcessingStatusAcquisition.Abandoned _deadlinePassed = new("The deadline passed.");

    private readonly WorkflowCallbackStateService _stateService;
    private readonly IInstanceMutationClient _mutationClient;
    private readonly IWorkflowEngineService _workflowEngineService;
    private readonly TimeProvider _timeProvider;

    public ProcessingStatusAcquirer(
        WorkflowCallbackStateService stateService,
        IInstanceMutationClient mutationClient,
        IWorkflowEngineService workflowEngineService,
        TimeProvider? timeProvider = null
    )
    {
        _stateService = stateService;
        _mutationClient = mutationClient;
        _workflowEngineService = workflowEngineService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Attempts the idle-to-processing transition for the snapshot carried in <paramref name="state"/>.
    /// </summary>
    public async Task<ProcessingStatusAcquisition> Acquire(
        InstanceIdentifier instanceId,
        AppCallbackPayload payload,
        Actor actor,
        string state,
        string? collectionKey,
        CancellationToken cancellationToken
    )
    {
        if (!TryReadPayload(payload.Payload, out AcquireProcessingStatusPayload? acquirePayload))
        {
            return new ProcessingStatusAcquisition.Rejected(
                "AcquireProcessingStatus payload is invalid",
                "InvalidPayloadException"
            );
        }

        if (acquirePayload is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(collectionKey);
        }

        WorkflowCallbackState callbackState = _stateService.ReadState(instanceId, state);
        if (callbackState.Instance.Process is not { } process)
        {
            return new ProcessingStatusAcquisition.Rejected(
                "Workflow process status acquisition requires an initialized process state.",
                nameof(InvalidOperationException)
            );
        }

        if (acquirePayload is not null)
        {
            ProcessEngine.ApplyExecutionContext(
                acquirePayload.ProcessStateChange,
                actor,
                payload.ExecutionReferenceTime
            );
        }

        // StepId is stable across retries and prevents duplicate Storage mutations.
        var preconditions = new StorageWritePreconditions(
            ProcessStateVersion: callbackState.ProcessStateVersion,
            InstanceVersion: callbackState.InstanceVersion,
            IdempotencyKey: payload.StepId.ToString()
        );
        ServiceResult<InstanceMutationWithStorageMetadata, ProcessingStatusAcquisition.Abandoned> committed;
        try
        {
            committed = acquirePayload is PreparedTransitionAcquirePayload prepared
                ? await CommitPrepared(instanceId, prepared, preconditions, cancellationToken)
                : await Claim(instanceId, process, preconditions, cancellationToken);
        }
        catch (PlatformHttpException exception) when (StorageInstanceMoved.Is(exception))
        {
            return acquirePayload is null
                ? new ProcessingStatusAcquisition.Rejected(
                    "The instance changed before its initial process could claim it.",
                    exception.GetType().Name
                )
                : new ProcessingStatusAcquisition.Superseded(exception);
        }

        if (!committed.Success)
        {
            return committed.Error;
        }

        InstanceMutationWithStorageMetadata result = committed.Ok;

        if (
            result.Metadata.InstanceVersion is not { } instanceVersion
            || result.Metadata.ProcessStateVersion is not { } processStateVersion
        )
        {
            throw new InvalidOperationException(
                $"Storage did not return complete versions after acquiring processing status for instance '{instanceId}'."
            );
        }

        // Acquisition changes only process status, so captured forms must still describe the returned snapshot.
        foreach (FormDataEntry entry in callbackState.FormData)
        {
            DataElement? original = callbackState.Instance.Data?.FirstOrDefault(element => element.Id == entry.Id);
            DataElement? acquired = result.Instance.Data?.FirstOrDefault(element => element.Id == entry.Id);
            if (
                original is null
                || acquired is null
                || !StringComparer.Ordinal.Equals(original.BlobVersionId, acquired.BlobVersionId)
            )
            {
                throw new InvalidOperationException(
                    $"Captured form data element '{entry.Id}' does not match the acquired Storage snapshot for instance '{instanceId}'."
                );
            }
        }

        string acquiredState = _stateService.SealState(
            callbackState with
            {
                Instance = result.Instance,
                InstanceVersion = instanceVersion,
                ProcessStateVersion = processStateVersion,
            }
        );

        if (acquirePayload is not null)
        {
            await _workflowEngineService.EnqueueDependentProcessNext(
                result.Instance,
                acquirePayload.ProcessStateChange,
                payload.WorkflowId,
                collectionKey
                    ?? throw new InvalidOperationException("A process-next continuation requires a collection key."),
                acquiredState,
                actor,
                acquirePayload.RequestFinalizedTask,
                idempotencyKey: null,
                cancellationToken
            );
        }

        return new ProcessingStatusAcquisition.Acquired(acquiredState);
    }

    /// <summary>
    /// Claims the instance, which Storage replays for a retry of the step.
    /// </summary>
    private Task<InstanceMutationWithStorageMetadata> Claim(
        InstanceIdentifier instanceId,
        ProcessState process,
        StorageWritePreconditions preconditions,
        CancellationToken cancellationToken
    )
    {
        // Storage replaces the whole process; version fences protect this snapshot copy.
        ProcessState processingState = process.Copy();
        processingState.Status = ProcessStatus.Processing;
        return _mutationClient.CommitInstanceMutationWithStorageMetadata(
            instanceId.InstanceOwnerPartyId,
            instanceId.InstanceGuid,
            new StorageInstanceMutationRequest
            {
                ExpectedProcessStatus = ProcessStatus.Idle,
                ProcessState = new StorageInstanceMutationProcessStateUpdate { State = processingState, Events = [] },
            },
            StorageInstanceMutationContent.None,
            StorageAuthenticationMethod.ServiceOwner(),
            preconditions,
            cancellationToken
        );
    }

    /// <summary>
    /// Commits the mutation the request prepared together with the claim. Past the deadline the request no longer
    /// waits, so the prepared mutation is discarded first: the commit only replays an earlier attempt's commit, whose
    /// answer was lost, and otherwise finds it gone.
    /// </summary>
    private async Task<
        ServiceResult<InstanceMutationWithStorageMetadata, ProcessingStatusAcquisition.Abandoned>
    > CommitPrepared(
        InstanceIdentifier instanceId,
        PreparedTransitionAcquirePayload prepared,
        StorageWritePreconditions preconditions,
        CancellationToken cancellationToken
    )
    {
        Guid preparedMutationId = prepared.PreparedMutationId;
        bool pastDeadline = _timeProvider.GetUtcNow() > prepared.Deadline;
        if (pastDeadline)
        {
            await _mutationClient.DiscardPreparedInstanceMutation(
                instanceId.InstanceOwnerPartyId,
                instanceId.InstanceGuid,
                preparedMutationId,
                cancellationToken
            );
        }

        try
        {
            return await _mutationClient.CommitPreparedInstanceMutation(
                instanceId.InstanceOwnerPartyId,
                instanceId.InstanceGuid,
                new StorageInstanceMutationCommitPreparedRequest
                {
                    ExpectedProcessStatus = ProcessStatus.Idle,
                    CommitPrepared = new StorageInstanceMutationCommitPrepared
                    {
                        Id = preparedMutationId,
                        ProcessStatus = ProcessStatus.Processing,
                    },
                },
                preconditions,
                cancellationToken
            );
        }
        catch (StoragePreparedMutationGoneException)
        {
            return pastDeadline
                ? _deadlinePassed
                : new ProcessingStatusAcquisition.Abandoned("The prepared mutation is gone.");
        }
    }

    private static bool TryReadPayload(string? payload, out AcquireProcessingStatusPayload? acquirePayload)
    {
        acquirePayload = null;
        if (payload is null)
        {
            return true;
        }

        try
        {
            acquirePayload =
                CommandPayloadSerializer.Deserialize<CommandRequestPayload>(payload) as AcquireProcessingStatusPayload;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return false;
        }

        if (
            acquirePayload is PreparedTransitionAcquirePayload prepared
            && (prepared.PreparedMutationId == Guid.Empty || prepared.Deadline == default)
        )
        {
            return false;
        }

        return acquirePayload?.ProcessStateChange
                is {
                    OldProcessState.CurrentTask.ElementId.Length: > 0,
                    NewProcessState: { } nextState,
                    Events.Count: > 0
                } transition
            && nextState
                is { CurrentTask.ElementId.Length: > 0, EndEvent: null }
                    or { CurrentTask: null, EndEvent.Length: > 0 }
            && transition.Events.All(instanceEvent =>
                instanceEvent is { EventType.Length: > 0, ProcessInfo: not null }
            );
    }
}

internal abstract record ProcessingStatusAcquisition
{
    private ProcessingStatusAcquisition() { }

    internal sealed record Acquired(string State) : ProcessingStatusAcquisition;

    /// <summary>
    /// A lost process/next acquire completes without a continuation.
    /// </summary>
    internal sealed record Superseded(PlatformHttpException Exception) : ProcessingStatusAcquisition;

    /// <summary>
    /// An acquire past its deadline, or whose prepared mutation is gone, completes without a continuation. Nothing
    /// was committed.
    /// </summary>
    internal sealed record Abandoned(string Reason) : ProcessingStatusAcquisition;

    /// <summary>
    /// A permanent callback failure.
    /// </summary>
    internal sealed record Rejected(string Message, string ExceptionType) : ProcessingStatusAcquisition;
}
