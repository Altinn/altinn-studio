using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using WorkflowEngine.Models;

namespace WorkflowEngine.Core;

/// <summary>
/// Thread-safe tracker of workflow IDs currently being processed by this host instance.
/// Used by <see cref="HeartbeatService"/> to batch-update heartbeats and by
/// <see cref="WorkflowProcessor"/> to register/unregister in-flight work.
/// Each tracked workflow is associated with a <see cref="CancellationTokenSource"/>
/// that can be triggered for explicit cancellation.
/// </summary>
internal sealed class InFlightTracker(TimeProvider timeProvider, ILogger<InFlightTracker> logger)
{
    private readonly ConcurrentDictionary<Guid, (CancellationTokenSource Cts, Workflow Workflow)> _workflows = new();

    public bool IsEmpty => _workflows.IsEmpty;

    public bool TryAdd(Guid workflowId, CancellationTokenSource cts, Workflow workflow) =>
        _workflows.TryAdd(workflowId, (cts, workflow));

    public void Remove(Guid workflowId) => _workflows.TryRemove(workflowId, out _);

    /// <summary>
    /// Attempts to cancel a single in-flight workflow by triggering its CTS.
    /// Also stamps <see cref="Workflow.CancellationRequestedAt"/> on the in-memory object
    /// so the handler can distinguish explicit cancellation from host shutdown.
    /// Returns true if the workflow was found and cancellation was requested.
    /// </summary>
    public bool TryCancel(Guid workflowId)
    {
        if (!_workflows.TryGetValue(workflowId, out var entry))
            return false;

        // Stamp the in-memory workflow before firing the CTS so the handler sees it
        entry.Workflow.CancellationRequestedAt ??= timeProvider.GetUtcNow();

        _ = Cancel(workflowId, entry.Cts);

        return true;
    }

    /// <summary>
    /// Batch-cancels multiple in-flight workflows.
    /// Used by <see cref="CancellationWatcherService"/> for cross-pod cancellation propagation.
    /// </summary>
    public void TryCancel(IReadOnlyList<Guid> workflowIds)
    {
        foreach (var id in workflowIds)
        {
            TryCancel(id);
        }
    }

    /// <summary>
    /// Cancels the in-flight workflows whose lease the database no longer shows, so this host stops running a
    /// workflow another worker may hold. Returns how many it canceled.
    /// </summary>
    /// <remarks>
    /// A workflow counts only if it is still tracked under the same lease and is still <c>Processing</c> in memory.
    /// The handler sets a new status in memory before the write-back that clears its own lease, so a workflow this
    /// host has just finished is never taken for one it lost. A workflow tracked again under a new lease is left
    /// alone too.
    /// </remarks>
    public int CancelLostLeases(IEnumerable<(Guid WorkflowId, Guid LeaseToken)> lost)
    {
        var canceled = 0;
        foreach (var (workflowId, leaseToken) in lost)
        {
            if (!_workflows.TryGetValue(workflowId, out var entry))
                continue;

            var workflow = entry.Workflow;
            if (workflow.LeaseToken != leaseToken || workflow.Status != PersistentItemStatus.Processing)
                continue;

            workflow.LeaseLost = true;
            _ = Cancel(workflowId, entry.Cts);
            canceled++;
        }

        return canceled;
    }

    /// <summary>
    /// Requests the cancellation before it returns, but runs the token's callbacks on the thread pool. They belong to
    /// the command, so one that blocks or throws must not hold up the heartbeats or the other workflows' cancellations.
    /// </summary>
    private async Task Cancel(Guid workflowId, CancellationTokenSource cts)
    {
        try
        {
            await cts.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // CTS was already disposed by the worker finishing — benign race
        }
        catch (Exception ex)
        {
            logger.CancellationCallbackFailed(workflowId, ex);
        }
    }

    public IReadOnlyList<Guid> GetSnapshotIds() => [.. _workflows.Keys];

    /// <summary>
    /// Snapshot of (workflowId, leaseToken) pairs for every in-flight workflow.
    /// </summary>
    /// <remarks>
    /// <c>FetchAndLockWorkflows</c> always stamps a fresh <c>LeaseToken</c>, so the
    /// <c>?? throw</c> is an invariant check, not a runtime code path.
    /// </remarks>
    public IReadOnlyList<(Guid WorkflowId, Guid LeaseToken)> GetSnapshotLeases() =>
        _workflows
            .Select(kvp =>
                (
                    kvp.Key,
                    kvp.Value.Workflow.LeaseToken
                        ?? throw new InvalidOperationException(
                            $"Workflow {kvp.Key} tracked without a LeaseToken; expected FetchAndLockWorkflows to stamp one"
                        )
                )
            )
            .ToList();

    /// <summary>
    /// Attempts to retrieve the in-memory <see cref="Workflow"/> object for a tracked workflow.
    /// The returned object is the live reference being mutated by the processing pipeline,
    /// so its <see cref="Workflow.Steps"/> reflect real-time in-memory state (e.g. step status
    /// transitions to <see cref="Models.PersistentItemStatus.Processing"/> before command execution).
    /// </summary>
    public bool TryGetWorkflow(Guid workflowId, out Workflow? workflow)
    {
        if (_workflows.TryGetValue(workflowId, out var entry))
        {
            workflow = entry.Workflow;
            return true;
        }

        workflow = null;
        return false;
    }
}

internal static partial class InFlightTrackerLogs
{
    [LoggerMessage(LogLevel.Warning, "Workflow {WorkflowId} was canceled, but a cancellation callback threw")]
    internal static partial void CancellationCallbackFailed(
        this ILogger<InFlightTracker> logger,
        Guid workflowId,
        Exception ex
    );
}
