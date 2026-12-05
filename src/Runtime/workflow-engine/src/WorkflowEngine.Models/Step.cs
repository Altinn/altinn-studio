// CA1716: Identifiers should not match keywords (https://github.com/dotnet/roslyn-analyzers/issues/1858)
#pragma warning disable CA1716

namespace WorkflowEngine.Models;

/// <summary>
/// A Step is a single unit of work within a <see cref="Workflow"/>.
/// Steps execute in ascending <see cref="ProcessingOrder"/>.
/// </summary>
public sealed record Step : PersistentItem
{
    /// <summary>
    /// Zero-based execution order within the parent workflow.
    /// </summary>
    public required int ProcessingOrder { get; init; }

    /// <summary>
    /// The command this step executes. Resolved against the engine's command registry at runtime.
    /// </summary>
    public required CommandDefinition Command { get; init; }

    /// <summary>
    /// Optional per-step retry strategy. When <c>null</c>, the engine uses <see cref="EngineSettings.DefaultStepRetryStrategy"/>.
    /// </summary>
    public RetryStrategy? RetryStrategy { get; init; }

    /// <summary>
    /// Number of times this step has been requeued after a retryable failure.
    /// Reset when the step defers: a deferral is a successful execution, so retry counting
    /// bounds consecutive failures between deferrals rather than failures across the step's lifetime.
    /// </summary>
    public int RequeueCount { get; set; }

    /// <summary>
    /// When the current run of consecutive failures began: the failed attempt that took
    /// <see cref="RequeueCount"/> from 0 to 1. Set exactly while <see cref="RequeueCount"/> is above 0, so it is
    /// cleared with it when the step defers or is resumed, and kept after completion like the count.
    /// </summary>
    public DateTimeOffset? FirstFailedAt { get; set; }

    /// <summary>
    /// Number of times this step has deferred (<see cref="ExecutionStatus.Deferred"/>).
    /// Available to commands via <see cref="CommandExecutionContext.Step"/> for adaptive poll cadence.
    /// </summary>
    public int DeferCount { get; set; }

    /// <summary>
    /// When this step deferred for the first time. Anchors the wait budget
    /// (<see cref="CommandDefinition.WaitBudget"/>): a deferral from an attempt that started at or past
    /// <c>FirstDeferredAt + budget</c> fails the step. Kept after completion as a historical record;
    /// cleared on resume.
    /// </summary>
    public DateTimeOffset? FirstDeferredAt { get; set; }

    /// <summary>
    /// When this step deferred most recently. Anchors the <see cref="RetryStrategy"/> deadline for
    /// errors after a deferral, so a long wait does not consume the retry allowance. Must not be
    /// conflated with <see cref="PersistentItem.UpdatedAt"/>, which advances on every write-back and
    /// would slide that deadline forward indefinitely. Cleared on resume.
    /// </summary>
    public DateTimeOffset? LastDeferredAt { get; set; }

    /// <summary>
    /// The reason given by this step's most recent deferral — the command's own words for why it is
    /// waiting. Surfaced on status reads so consumers can show what a <see cref="PersistentItemStatus.Waiting"/>
    /// step is waiting for. Overwritten on every deferral (a stale reason is worse than none) and
    /// cleared on resume alongside the defer anchors.
    /// </summary>
    public string? LastDeferReason { get; set; }

#pragma warning disable CA1002, CA2227 // Mutable domain entity — List<T> with setter is intentional
    /// <summary>
    /// Errors recorded across this step's execution attempts, in chronological order.
    /// </summary>
    public List<ErrorEntry> ErrorHistory { get; set; } = [];
#pragma warning restore CA1002, CA2227

    /// <summary>
    /// State produced by this step, passed as <see cref="CommandExecutionContext.StateIn"/> to the next step.
    /// </summary>
    public string? StateOut { get; set; }

    /// <summary>
    /// When the engine most recently began executing this step. Stamped at the start of every attempt —
    /// a retry, a re-execution after a deferral and a reclaim alike — and persisted by that attempt's
    /// write-backs (the first of which is fire-and-forget, so a persisted read of a
    /// <see cref="PersistentItemStatus.Processing"/> step may still show the previous attempt until the
    /// step settles). <c>null</c> until the step has run once; cleared on resume alongside the other
    /// per-attempt anchors. Against <see cref="PersistentItem.UpdatedAt"/> on a settled step it yields
    /// the last attempt's duration.
    /// </summary>
    public DateTimeOffset? ExecutionStartedAt { get; set; }

    /// <summary>
    /// When a shutdown or a cancellation last cut off an attempt of this step, or the reclaim sweep found one cut off.
    /// That attempt may have reached the command's target without any error recorded.
    /// </summary>
    public DateTimeOffset? InterruptedAt { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"[{nameof(Step)}.{Command.Type}] {OperationId} ({Status})";

    /// <inheritdoc/>
    public override int GetHashCode() => DatabaseId.GetHashCode();

    /// <summary>
    /// Records are equal when their <see cref="PersistentItem.DatabaseId"/> matches; the step row, not the in-memory snapshot, is the identity.
    /// </summary>
    public bool Equals(Step? other) => other?.DatabaseId == DatabaseId;
}
