using System.Text.Json.Serialization;
using WorkflowEngine.Models.JsonConverters;

namespace WorkflowEngine.Models;

/// <summary>
/// Lifecycle status shared by <see cref="Workflow"/> and <see cref="Step"/>.
/// </summary>
[JsonConverter(typeof(FlexibleEnumConverter<PersistentItemStatus>))]
// CA1027 reads the gap at 7 as a set of flags. The values are statuses.
#pragma warning disable CA1027
public enum PersistentItemStatus
#pragma warning restore CA1027
{
    /// <summary>
    /// The item is waiting to be processed.
    /// </summary>
    Enqueued = 0,

    /// <summary>
    ///  The item is currently being processed.
    /// </summary>
    Processing = 1,

    /// <summary>
    /// The item has been requeued after a failure.
    /// </summary>
    Requeued = 2,

    /// <summary>
    /// The item has completed successfully.
    /// </summary>
    Completed = 3,

    /// <summary>
    /// The item has completed with a failure.
    /// </summary>
    Failed = 4,

    /// <summary>
    /// The item has been canceled.
    /// </summary>
    Canceled = 5,

    /// <summary>
    /// The item was marked failed without running because a workflow it depends on failed.
    /// </summary>
    DependencyFailed = 6,

    // 7 was Abandoned, now retired. Never reuse it: statuses are stored as integers, and older pods and apps read 7
    // as Abandoned.

    /// <summary>
    /// The item executed successfully but the outcome it is waiting for is not available yet
    /// (<see cref="ExecutionStatus.Deferred"/>). Non-terminal and not a failure: the item is
    /// re-fetched once the workflow's <see cref="Workflow.BackoffUntil"/> elapses and the step is
    /// executed again. Unlike <see cref="Requeued"/>, waiting records no error history and does not
    /// count against the retry budget.
    /// </summary>
    Waiting = 8,

    /// <summary>
    /// Workflow-only. Parked from creation: the workflow exists, is durable and visible, and has not started — it
    /// is held until an external event releases it. Today the only such event is a mailbox rendezvous. Deliberately
    /// absent from the fetch gate's status list, so no worker ever picks it up: it holds no lease, no heartbeat and
    /// no backoff, and it has no timer of its own. Non-terminal, so dependents stay blocked and it counts as active.
    /// Never observed on a <see cref="Step"/>.
    /// </summary>
    Held = 9,
}
