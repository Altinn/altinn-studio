using System.Globalization;
using System.Text;
using Npgsql;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Models;

namespace WorkflowEngine.TestKit;

/// <summary>
/// A row that breaks one of the engine's state invariants.
/// </summary>
/// <param name="Invariant">One of the <see cref="EngineInvariants"/> names.</param>
/// <param name="Subject">The id of the workflow, step or mailbox that breaks it.</param>
/// <param name="Detail">The values that break it.</param>
public sealed record EngineInvariantViolation(string Invariant, string Subject, string Detail);

/// <summary>
/// The engine's state invariants, as one query over the database. Each holds in every committed state, not only when
/// the engine is idle, so the check is valid while workers are still running.
/// </summary>
/// <remarks>
/// The query is one statement so that it reads one snapshot. A check split over several statements could see a
/// mailbox close commit between two of them and report a violation that never existed.
/// </remarks>
public static class EngineInvariants
{
    /// <summary>A workflow holds a lease exactly while it is <c>Processing</c>.</summary>
    public const string LeaseIffProcessing = "workflow.lease-iff-processing";

    /// <summary>A workflow carries a heartbeat exactly while it is <c>Processing</c>.</summary>
    public const string HeartbeatIffProcessing = "workflow.heartbeat-iff-processing";

    /// <summary>A completed workflow completed every step.</summary>
    public const string CompletedWorkflowCompletedSteps = "workflow.completed-has-completed-steps";

    /// <summary>
    /// A completed workflow ran after its dependencies finished well. A dependency that was resumed since may have
    /// changed status after the dependent ran, so it is left out.
    /// </summary>
    public const string CompletedAfterDependencies = "workflow.completed-after-dependencies";

    /// <summary>Steps run in order, so a completed step has only completed steps before it.</summary>
    public const string StepsCompleteInOrder = "step.completed-in-order";

    /// <summary><c>Held</c> is a workflow status only.</summary>
    public const string StepNeverHeld = "step.never-held";

    /// <summary>Both mailbox logs are gapless and their counters count them.</summary>
    public const string DeliveriesGapless = "mailbox.deliveries-gapless";

    /// <inheritdoc cref="DeliveriesGapless"/>
    public const string ReceiversGapless = "mailbox.receivers-gapless";

    /// <summary>The deadline is fixed at mint as <c>createdAt + timeout</c>.</summary>
    public const string DeadlineFixedAtMint = "mailbox.deadline-fixed-at-mint";

    /// <summary>A registration is claimed only after it is released.</summary>
    public const string ClaimedAfterRelease = "mailbox.claimed-after-release";

    /// <summary>Every receive workflow registers at a position in its mailbox, whatever status it was created in.</summary>
    public const string ReceiverRegistered = "mailbox.receiver-registered";

    /// <summary>A <c>Held</c> receiver is parked: its registration is held and not yet released.</summary>
    public const string HeldReceiverParked = "mailbox.held-receiver-parked";

    /// <summary>A delivery wakes the receiver at its position in the same transaction, so no wake is lost.</summary>
    public const string WakeNotLost = "mailbox.wake-not-lost";

    /// <summary>Closing a mailbox releases every receiver parked on it.</summary>
    public const string ClosureReleasesParked = "mailbox.closure-releases-parked";

    /// <summary>
    /// A released receiver's answer is frozen: either a message stands at its position, or the mailbox is closed and
    /// none can arrive.
    /// </summary>
    public const string ReleasedMeaningFrozen = "mailbox.released-meaning-frozen";

    /// <summary>
    /// A receiver that can run has been released, either at enqueue or by leaving <c>Held</c>, so the
    /// <see cref="ReleasedMeaningFrozen"/> check covers it.
    /// </summary>
    public const string RunnableReceiverReleased = "mailbox.runnable-receiver-released";

    private const int MaxReported = 20;

    private const int Processing = (int)PersistentItemStatus.Processing;
    private const int Completed = (int)PersistentItemStatus.Completed;
    private const int Abandoned = (int)PersistentItemStatus.Abandoned;
    private const int Held = (int)PersistentItemStatus.Held;
    private const int Enqueued = (int)PersistentItemStatus.Enqueued;
    private const int Requeued = (int)PersistentItemStatus.Requeued;
    private const int Waiting = (int)PersistentItemStatus.Waiting;

    // Each branch returns (invariant, subject, detail). Gapless means the positions are exactly 0 .. counter - 1:
    // the primary key makes them distinct, so count, min and max pin them down.
    private static readonly string _sql = $"""
        SELECT '{LeaseIffProcessing}', w.id::text, 'status=' || w.status || ' lease_token=' || coalesce(w.lease_token::text, 'null')
        FROM engine.workflows w
        WHERE (w.status = {Processing}) <> (w.lease_token IS NOT NULL)

        UNION ALL
        SELECT '{HeartbeatIffProcessing}', w.id::text, 'status=' || w.status || ' heartbeat_at=' || coalesce(w.heartbeat_at::text, 'null')
        FROM engine.workflows w
        WHERE (w.status = {Processing}) <> (w.heartbeat_at IS NOT NULL)

        UNION ALL
        SELECT '{CompletedWorkflowCompletedSteps}', w.id::text, 'step ' || s.id || ' status=' || s.status
        FROM engine.workflows w
        JOIN engine.steps s ON s.job_id = w.id
        WHERE w.status = {Completed} AND s.status <> {Completed}

        UNION ALL
        SELECT '{CompletedAfterDependencies}', w.id::text, 'dependency ' || d.id || ' status=' || d.status
        FROM engine.workflows w
        JOIN engine.workflow_dependency wd ON wd.workflow_id = w.id
        JOIN engine.workflows d ON d.id = wd.depends_on_workflow_id
        WHERE w.status = {Completed}
          AND d.status NOT IN ({Completed}, {Abandoned})
          AND d.resumed_at IS NULL

        UNION ALL
        SELECT '{StepsCompleteInOrder}', s.id::text, 'earlier step ' || e.id || ' status=' || e.status
        FROM engine.steps s
        JOIN engine.steps e ON e.job_id = s.job_id AND e.processing_order < s.processing_order
        WHERE s.status = {Completed} AND e.status <> {Completed}

        UNION ALL
        SELECT '{StepNeverHeld}', s.id::text, 'workflow ' || s.job_id
        FROM engine.steps s
        WHERE s.status = {Held}

        UNION ALL
        SELECT '{DeliveriesGapless}', m.id::text,
               'next_idx=' || m.next_idx || ' count=' || count(d.idx) || ' min=' || coalesce(min(d.idx)::text, 'null') || ' max=' || coalesce(max(d.idx)::text, 'null')
        FROM engine.mailboxes m
        LEFT JOIN engine.mailbox_deliveries d ON d.mailbox_id = m.id
        GROUP BY m.id, m.next_idx
        HAVING count(d.idx) <> m.next_idx OR coalesce(min(d.idx), 0) < 0 OR coalesce(max(d.idx), -1) <> m.next_idx - 1

        UNION ALL
        SELECT '{ReceiversGapless}', m.id::text,
               'next_seq=' || m.next_seq || ' count=' || count(r.seq) || ' min=' || coalesce(min(r.seq)::text, 'null') || ' max=' || coalesce(max(r.seq)::text, 'null')
        FROM engine.mailboxes m
        LEFT JOIN engine.mailbox_receivers r ON r.mailbox_id = m.id
        GROUP BY m.id, m.next_seq
        HAVING count(r.seq) <> m.next_seq OR coalesce(min(r.seq), 0) < 0 OR coalesce(max(r.seq), -1) <> m.next_seq - 1

        UNION ALL
        SELECT '{DeadlineFixedAtMint}', m.id::text, 'created_at=' || m.created_at || ' timeout=' || m.timeout || ' deadline=' || m.deadline
        FROM engine.mailboxes m
        WHERE abs(extract(epoch FROM m.deadline - (m.created_at + m.timeout))) > 0.001

        UNION ALL
        SELECT '{ClaimedAfterRelease}', r.workflow_id::text, 'mailbox ' || r.mailbox_id || ' seq=' || r.seq
        FROM engine.mailbox_receivers r
        WHERE r.claimed_at IS NOT NULL AND r.released_at IS NULL

        UNION ALL
        SELECT '{ReceiverRegistered}', w.id::text,
               'mailbox ' || w.mailbox_id || ' registration=' || coalesce(r.mailbox_id::text || '/' || r.seq, 'none')
        FROM engine.workflows w
        JOIN engine.mailboxes m ON m.id = w.mailbox_id
        LEFT JOIN engine.mailbox_receivers r ON r.workflow_id = w.id
        WHERE r.mailbox_id IS DISTINCT FROM w.mailbox_id

        UNION ALL
        SELECT '{HeldReceiverParked}', w.id::text,
               'mailbox_id=' || coalesce(w.mailbox_id::text, 'null') || ' held_at=' || coalesce(r.held_at::text, 'null') || ' released_at=' || coalesce(r.released_at::text, 'null')
        FROM engine.workflows w
        LEFT JOIN engine.mailbox_receivers r ON r.workflow_id = w.id
        WHERE w.status = {Held}
          AND (w.mailbox_id IS NULL OR r.workflow_id IS NULL OR r.held_at IS NULL OR r.released_at IS NOT NULL)

        UNION ALL
        SELECT '{WakeNotLost}', w.id::text, 'mailbox ' || r.mailbox_id || ' has a delivery at seq=' || r.seq
        FROM engine.workflows w
        JOIN engine.mailbox_receivers r ON r.workflow_id = w.id
        JOIN engine.mailbox_deliveries d ON d.mailbox_id = r.mailbox_id AND d.idx = r.seq
        WHERE w.status = {Held}

        UNION ALL
        SELECT '{ClosureReleasesParked}', w.id::text, 'mailbox ' || m.id || ' is ' || m.status
        FROM engine.workflows w
        JOIN engine.mailbox_receivers r ON r.workflow_id = w.id
        JOIN engine.mailboxes m ON m.id = r.mailbox_id
        WHERE w.status = {Held} AND m.status <> '{MailboxStatusMap.Open}'

        UNION ALL
        SELECT '{ReleasedMeaningFrozen}', r.workflow_id::text, 'mailbox ' || r.mailbox_id || ' seq=' || r.seq || ' is open with no delivery'
        FROM engine.mailbox_receivers r
        JOIN engine.mailboxes m ON m.id = r.mailbox_id
        WHERE r.released_at IS NOT NULL
          AND m.status = '{MailboxStatusMap.Open}'
          AND NOT EXISTS (SELECT 1 FROM engine.mailbox_deliveries d WHERE d.mailbox_id = r.mailbox_id AND d.idx = r.seq)

        UNION ALL
        SELECT '{RunnableReceiverReleased}', w.id::text, 'status=' || w.status || ' released_at=null'
        FROM engine.workflows w
        JOIN engine.mailbox_receivers r ON r.workflow_id = w.id
        WHERE r.released_at IS NULL AND w.status IN ({Enqueued}, {Processing}, {Requeued}, {Waiting})

        ORDER BY 1, 2
        """;

    /// <summary>
    /// Returns every row that breaks an invariant.
    /// </summary>
    public static async Task<IReadOnlyList<EngineInvariantViolation>> FindViolations(
        string connectionString,
        CancellationToken cancellationToken = default
    )
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
#pragma warning disable CA2100 // The query is built from constants only.
        await using var command = new NpgsqlCommand(_sql, connection);
#pragma warning restore CA2100
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var violations = new List<EngineInvariantViolation>();
        while (await reader.ReadAsync(cancellationToken))
        {
            violations.Add(new EngineInvariantViolation(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return violations;
    }

    /// <summary>
    /// Fails with every broken invariant listed, or returns when they all hold.
    /// </summary>
    public static async Task AssertHold(string connectionString, CancellationToken cancellationToken = default)
    {
        var violations = await FindViolations(connectionString, cancellationToken);
        if (violations.Count == 0)
            return;

        var message = new StringBuilder();
        message.AppendLine(CultureInfo.InvariantCulture, $"{violations.Count} engine invariant violation(s):");
        foreach (var v in violations.Take(MaxReported))
        {
            message.AppendLine(CultureInfo.InvariantCulture, $"  {v.Invariant}  {v.Subject}  {v.Detail}");
        }
        if (violations.Count > MaxReported)
            message.AppendLine(CultureInfo.InvariantCulture, $"  … and {violations.Count - MaxReported} more");

        Assert.Fail(message.ToString());
    }
}
