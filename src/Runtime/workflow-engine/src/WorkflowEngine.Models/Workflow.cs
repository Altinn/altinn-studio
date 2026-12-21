using System.Text.Json;

namespace WorkflowEngine.Models;

/// <summary>
/// A Workflow defines a logical collection of <see cref="Step">Steps</see> along with optional
/// dependencies and links to other workflows.
/// </summary>
public sealed record Workflow : PersistentItem
{
    /// <summary>
    /// Optional collection key shared by all workflows in a batch.
    /// Used for grouping and looking up related workflows.
    /// </summary>
    public string? CollectionKey { get; init; }

    /// <summary>
    /// The idempotency key for this workflow, unique within a namespace.
    /// </summary>
    public required string IdempotencyKey { get; set; }

    /// <summary>
    /// Primary isolation boundary. Idempotency keys are unique within a namespace.
    /// Example: an instance GUID, a customer ID, a project ID — whatever the host defines.
    /// </summary>
    public required string Namespace { get; init; }

    /// <summary>
    /// Opaque context passed to the commands at execution time.
    /// The engine stores but never inspects this. Handlers deserialize what they need.
    /// Example: {"actor":{...}, "commandEndpoint":"..."}
    /// </summary>
    public JsonElement? Context { get; init; }

    /// <summary>
    /// Optional earliest time at which the workflow may begin execution.
    /// Workflows scheduled in the future are skipped by the fetch query until this time is reached.
    /// </summary>
    public DateTimeOffset? StartAt { get; init; }

    /// <summary>
    /// Earliest time at which the workflow is eligible for re-fetch after a retryable failure.
    /// Set by the engine based on the active <see cref="Step.RetryStrategy"/>.
    /// </summary>
    public DateTimeOffset? BackoffUntil { get; set; }

    /// <summary>
    /// Scheduling gate written by the failure-storm throttling circuit breaker: while set to a
    /// future time, the fetch query skips this workflow (only when throttling is enabled).
    /// A gate parallel to <see cref="BackoffUntil"/>, never a replacement — <see cref="BackoffUntil"/>
    /// stays purely the retry/schedule clock, so throttle effects remain identifiable and undoable.
    /// <c>null</c> when the workflow is not throttled.
    /// </summary>
    public DateTimeOffset? ThrottledUntil { get; set; }

    /// <summary>
    /// Last time the owning worker proved liveness for this workflow.
    /// A workflow whose heartbeat falls outside <see cref="EngineSettings.StaleWorkflowThreshold"/>
    /// is considered stale and may be reclaimed by another worker.
    /// </summary>
    public DateTimeOffset? HeartbeatAt { get; set; }

    /// <summary>
    /// Number of times this workflow has been reclaimed from a stale worker.
    /// Once <see cref="EngineSettings.MaxReclaimCount"/> is reached the workflow is treated as poisoned and failed.
    /// </summary>
    public int ReclaimCount { get; set; }

    /// <summary>
    /// Per-fetch lease identifier. <c>null</c> until the workflow is first fetched; a fresh token is
    /// then issued on every fetch by the engine and asserted on heartbeat and write-back to prevent
    /// a stale worker from writing over a workflow that has been reclaimed by another host. Cleared
    /// on every transition out of <c>Processing</c> (terminal write-back, resume, poisoned failure,
    /// stale reclaim) to maintain the invariant "<c>LeaseToken IS NOT NULL iff Status = Processing</c>",
    /// which is what makes a frozen owner's later CAS fail deterministically.
    /// </summary>
    public Guid? LeaseToken { get; set; }

    /// <summary>
    /// The workflow's steps, in declaration order. Execution order is determined by <see cref="Step.ProcessingOrder"/>.
    /// </summary>
    public required IReadOnlyList<Step> Steps { get; init; }

    /// <summary>
    /// Captured W3C trace context (traceparent/tracestate) of the caller that enqueued this workflow.
    /// Used to link engine-side activities back to the originating client trace.
    /// </summary>
    public string? DistributedTraceContext { get; set; }

    /// <summary>
    /// When cancellation was requested for this workflow. <c>null</c> if no cancellation has been requested.
    /// Polled by the cancellation watcher to propagate cancellation across pods.
    /// </summary>
    public DateTimeOffset? CancellationRequestedAt { get; set; }

    /// <summary>
    /// Workflows that must complete before this one is eligible for execution.
    /// </summary>
    public IEnumerable<Workflow>? Dependencies { get; init; }

    /// <summary>
    /// Workflows that declare this one as a dependency. Inverse of <see cref="Dependencies"/>.
    /// </summary>
    public IEnumerable<Workflow>? Dependents { get; init; }

    /// <summary>
    /// Soft-linked workflows associated with this one (for grouping and dashboard navigation, no execution effect).
    /// </summary>
    public IEnumerable<Workflow>? Links { get; init; }

    /// <summary>
    /// Optional opaque state passed as <see cref="CommandExecutionContext.StateIn"/> to the first step.
    /// Subsequent steps receive the previous step's <see cref="Step.StateOut"/>.
    /// </summary>
    public string? InitialState { get; init; }

    /// <summary>
    /// The head directive this workflow was enqueued with (<see cref="WorkflowRequest.IsHead"/>),
    /// persisted verbatim. <c>false</c> marks an auxiliary workflow and <c>true</c> or <c>null</c> a
    /// primary one, so status consumers and telemetry can tell them apart without inspecting
    /// operation ids; <c>null</c> means natural leaf detection applied at enqueue.
    /// </summary>
    public bool? IsHead { get; init; }

    /// <summary>
    /// The mailbox this workflow receives from, or <c>null</c> on every ordinary workflow. The position is
    /// deliberately not here: it lives on the receivers registry, costing the hot enqueue <c>COPY</c> one
    /// nullable column rather than two.
    /// </summary>
    public Guid? MailboxId { get; init; }

    /// <summary>
    /// When a worker most recently began processing this workflow. Stamped on every attempt and persisted
    /// by that attempt's write-backs. <c>null</c> whenever the workflow is <see cref="PersistentItemStatus.Enqueued"/>
    /// — before the first attempt, and again after resume, a stale reclaim or dependency recovery return it
    /// there — and, on a persisted read, still null for a <see cref="PersistentItemStatus.Processing"/>
    /// workflow whose attempt has not written back yet. The gap from
    /// <see cref="PersistentItem.CreatedAt"/> is queue wait, and on a settled workflow
    /// the gap to <see cref="PersistentItem.UpdatedAt"/> is the last attempt's processing time — which is
    /// why consumers must not substitute <c>CreatedAt</c> for it.
    /// </summary>
    public DateTimeOffset? ExecutionStartedAt { get; set; }

    /// <summary>
    /// When the workflow was last resumed, directly or by a cascade. Null until the first resume.
    /// A resumed step's retry allowance is measured from no earlier than this.
    /// </summary>
    public DateTimeOffset? ResumedAt { get; init; }

    /// <summary>
    /// Failure classification for the current in-memory attempt, used to tag the
    /// workflow-failure metric (e.g. <c>wait_expired</c> vs the default <c>execution</c>).
    /// Not persisted.
    /// </summary>
    internal string? FailureReason { get; set; }

    /// <summary>
    /// Set when this host's heartbeat finds that the row no longer carries the lease this attempt holds, just before
    /// the attempt's cancellation fires. The handler then stops without writing, as it would on a refused write-back.
    /// Not persisted.
    /// </summary>
    internal bool LeaseLost { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"[{GetType().Name}] {OperationId} ({Status})";

    /// <inheritdoc/>
    public override int GetHashCode() => DatabaseId.GetHashCode();

    /// <summary>
    /// Records are equal when their <see cref="PersistentItem.DatabaseId"/> matches; the workflow row, not the in-memory snapshot, is the identity.
    /// </summary>
    public bool Equals(Workflow? other) => other?.DatabaseId == DatabaseId;
}
