using WorkflowEngine.Models;

// CA1716: Identifiers should not match keywords (https://github.com/dotnet/roslyn-analyzers/issues/1858)
#pragma warning disable CA1716

namespace WorkflowEngine.Data.Repository;

internal interface IEngineRepository
{
    /// <summary>
    /// Gets active workflows with cursor-based pagination.
    /// Results are ordered by ID (UUIDv7 = chronological). Pass the <paramref name="cursor"/> from
    /// <see cref="CursorPaginatedResult.NextCursor"/> to fetch the next page.
    /// Set <paramref name="includeTotalCount"/> to true to include the total count (adds a COUNT query).
    /// </summary>
    Task<CursorPaginatedResult> GetActiveWorkflows(
        int pageSize,
        Guid? cursor = null,
        bool includeTotalCount = false,
        string? collectionKey = null,
        string? ns = null,
        IReadOnlyDictionary<string, string>? labelFilters = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets scheduled workflows with cursor-based pagination.
    /// Results are ordered by ID (UUIDv7 = chronological). Pass the <paramref name="cursor"/> from
    /// <see cref="CursorPaginatedResult.NextCursor"/> to fetch the next page.
    /// </summary>
    Task<CursorPaginatedResult> GetScheduledWorkflows(
        int pageSize,
        Guid? cursor = null,
        string? ns = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Queries workflows by status with cursor-based pagination (ID DESC = newest first).
    /// Replaces both <c>GetFinishedWorkflows</c> and <c>QueryWorkflowsWithCount</c>.
    /// Set <paramref name="includeTotalCount"/> to true to include the total count (adds a COUNT query).
    /// </summary>
    /// <remarks>
    /// <paramref name="role"/> filters on <see cref="WorkflowRole"/>: primary matches workflows whose
    /// persisted <c>isHead</c> directive is anything but <c>false</c> (i.e. <c>true</c> or unset),
    /// auxiliary matches exactly <c>isHead = false</c>, and <see langword="null"/> applies no filter.
    /// </remarks>
    Task<CursorPaginatedResult> QueryWorkflows(
        int pageSize,
        IReadOnlyCollection<PersistentItemStatus> statuses,
        Guid? cursor = null,
        bool includeTotalCount = false,
        string? search = null,
        DateTimeOffset? since = null,
        bool retriedOnly = false,
        Dictionary<string, string>? labelFilters = null,
        string? namespaceFilter = null,
        string? collectionKey = null,
        WorkflowRole? role = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets distinct values for a given label key, optionally filtered by namespace.
    /// </summary>
    Task<IReadOnlyList<string>> GetDistinctLabelValues(
        string labelKey,
        string? ns = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets all distinct namespace values across all workflows, ordered alphabetically.
    /// </summary>
    Task<IReadOnlyList<string>> GetDistinctNamespaces(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the number of active workflows.
    /// </summary>
    Task<int> CountActiveWorkflows(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the number of workflows the fetch gate could claim right now — active workflows minus
    /// those parked behind a future <c>StartAt</c> or <c>BackoffUntil</c> (or, when throttling is
    /// enabled, a future <c>ThrottledUntil</c> — the count mirrors the fetch gate variant the
    /// process selected at startup). Unlike
    /// <see cref="CountActiveWorkflows"/> this reaching zero means the engine is quiescent: a parked
    /// workflow holds no lease and no transaction, and will not wake on its own before its timer.
    /// </summary>
    Task<int> CountRunnableWorkflows(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the number of scheduled workflows.
    /// </summary>
    Task<int> CountScheduledWorkflows(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the number of failed workflows.
    /// </summary>
    Task<int> CountFailedWorkflows(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the number of successfully completed workflows.
    /// </summary>
    Task<int> CountSuccessfulWorkflows(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets workflow counts grouped by status in a single query, plus a separate count
    /// of scheduled workflows (enqueued with <c>StartAt</c> in the future).
    /// Uses an index-only scan on <c>IX_Workflows_Status</c> — much cheaper than
    /// running individual count queries with joins and subqueries.
    /// </summary>
    Task<WorkflowStatusCounts> CountWorkflowsByStatus(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the number of incomplete and failed workflows per namespace and status, with the enqueued workflows that
    /// have a future <c>StartAt</c> counted apart as scheduled. Every count comes from one statement.
    /// </summary>
    Task<IReadOnlyList<NamespaceStatusCount>> CountIncompleteAndFailedWorkflowsByNamespace(
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the status of a workflow by its database ID and namespace, or null if not found.
    /// </summary>
    Task<PersistentItemStatus?> GetWorkflowStatus(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the status of a workflow together with the timestamp of the transition that produced
    /// it (<c>UpdatedAt</c>), or null if not found. Used by the abandon endpoint's idempotent
    /// replay path to report the original abandonment time rather than the replay time.
    /// </summary>
    Task<WorkflowStatusInfo?> GetWorkflowStatusInfo(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the full workflow (with steps) by database ID and namespace, or null if not found.
    /// </summary>
    Task<Workflow?> GetWorkflow(Guid workflowId, string ns, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the root workflow plus every workflow it can reach — directly or transitively,
    /// upstream or downstream — through dependency or link relations within <paramref name="ns"/>.
    /// Each returned <see cref="Workflow"/> has its steps, dependencies, dependents, and links
    /// eagerly loaded. Ordered by <c>CreatedAt</c>, then <c>Id</c>. Returns <c>null</c> if the
    /// root workflow does not exist in the given namespace. When <paramref name="limit"/> is set
    /// and the connected component is larger, only the most recently created workflows are
    /// hydrated and returned (the cap is applied before eager loading).
    /// </summary>
    Task<IReadOnlyList<Workflow>?> GetWorkflowDependencyGraph(
        Guid workflowId,
        string ns,
        int? limit = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Updates a workflow in the repository.
    /// </summary>
    Task UpdateWorkflow(Workflow workflow, bool updateTimestamp = true, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the specified step in the workflow repository.
    /// </summary>
    Task UpdateStep(Step step, bool updateTimestamp = true, CancellationToken cancellationToken = default);

    /// <summary>
    /// Batch-enqueues workflows with idempotency checking, COPY BINARY bulk insert, and dependency validation.
    /// </summary>
    Task<BatchEnqueueResult[]> BatchEnqueueWorkflows(
        IReadOnlyList<BufferedEnqueueRequest> requests,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Claims available workflows for processing using FOR UPDATE SKIP LOCKED, then loads them.
    /// Stale workflow reclaim and poisoned finalization run as separate sweeps in
    /// <c>DbMaintenanceService</c>; reclaimed rows re-enter this fetch as <c>Enqueued</c>.
    /// A claimed row whose lease token changed before the load is left out, so this can return fewer rows than it claimed.
    /// </summary>
    Task<List<Workflow>> FetchAndLockWorkflows(int count, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the <c>CancellationRequestedAt</c> flag on a workflow.
    /// Only affects workflows that are not already in a terminal state and not already flagged for cancellation.
    /// Returns true if the workflow was found and updated.
    /// </summary>
    Task<bool> RequestCancellation(
        Guid workflowId,
        string ns,
        DateTimeOffset requestedAt,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Returns the status and cancellation timestamp for a workflow, or null if the workflow does not exist.
    /// Used by the cancel endpoint to distinguish "already cancelling" from "already terminal" and "not found".
    /// </summary>
    Task<WorkflowCancellationInfo?> GetCancellationInfo(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Returns the subset of <paramref name="inFlightIds"/> that have a non-null <c>CancellationRequestedAt</c>.
    /// Used by <c>WorkflowEngine.Core.CancellationWatcherService</c> for cross-pod cancellation propagation.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetPendingCancellations(
        IReadOnlyList<Guid> inFlightIds,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Batch-updates HeartbeatAt for all specified workflow leases in a single statement.
    /// Used by the processor to prove liveness of in-flight workers.
    /// Skips workflows whose <c>UpdatedAt</c> is newer than <paramref name="staleThreshold"/> —
    /// a recent status write already proves liveness.
    /// Rows are only updated when the caller's <c>LeaseToken</c> matches the current value on the row;
    /// stale-token heartbeats silently no-op so a reclaimed row goes back to <c>HeartbeatAt</c> aging
    /// and remains stale-recoverable.
    /// </summary>
    Task BatchUpdateHeartbeats(
        IReadOnlyList<(Guid WorkflowId, Guid LeaseToken)> leases,
        TimeSpan staleThreshold,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Batch-updates multiple workflows and their dirty steps in a single transaction using raw SQL.
    /// Each workflow is only written when its <c>LeaseToken</c> still matches the value on the row —
    /// workflows that have been reclaimed by another host are silently rejected and their step updates
    /// are skipped. Returns the accepted/rejected split; callers should fault the corresponding
    /// submit-waiters with <c>LeaseLostException</c> on rejected ids.
    /// </summary>
    Task<BatchUpdateResult> BatchUpdateWorkflowsAndSteps(
        IReadOnlyList<BatchWorkflowStatusUpdate> updates,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Resumes a terminal workflow (Failed, Canceled, DependencyFailed, Abandoned) or a Requeued workflow
    /// by resetting it and its non-completed steps back to Enqueued. Clears CancellationRequestedAt,
    /// BackoffUntil, ThrottledUntil (an operator's explicit resume wins over the namespace circuit
    /// breaker), HeartbeatAt, and ReclaimCount. When <paramref name="cascade"/> is true, also resumes
    /// any transitively dependent workflows that are in DependencyFailed state.
    /// Returns the list of all resumed workflow IDs (primary + cascaded), or empty if
    /// the target workflow was not in a resumable state.
    /// </summary>
    Task<IReadOnlyList<Guid>> ResumeWorkflow(
        Guid workflowId,
        string ns,
        DateTimeOffset resumedAt,
        bool cascade = false,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Groups the namespace's Failed workflows by how they failed: the failed step, and the HTTP status and error
    /// type of its last error. Largest group first, at most <paramref name="maxGroups"/> of them. Each group
    /// carries the newest failure's message and workflow as a sample, and its largest message variants, at most
    /// <paramref name="maxVariants"/> of them.
    /// </summary>
    Task<IReadOnlyList<WorkflowFailureGroup>> GetFailureGroups(
        string ns,
        DateTimeOffset? failedFrom,
        DateTimeOffset? failedBefore,
        int maxGroups,
        int maxVariants,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Resumes up to <paramref name="limit"/> of the Failed workflows <paramref name="selection"/> picks, oldest
    /// failure first, and the dependents they left in DependencyFailed. Resets them as
    /// <see cref="ResumeWorkflow"/> does, except that each selected workflow becomes runnable at its own instant:
    /// the first at <paramref name="releaseFrom"/>, and each next one <paramref name="releaseInterval"/> later.
    /// Their dependents become runnable at <paramref name="resumedAt"/>, which puts them behind new work when what
    /// they depend on has finished. A workflow another transaction holds is skipped and stays in the remaining
    /// count. With a <paramref name="limit"/> of zero nothing is resumed and the matching workflows are counted.
    /// </summary>
    Task<BulkResumeResult> ResumeFailedWorkflows(
        string ns,
        WorkflowFailureSelection selection,
        int limit,
        DateTimeOffset resumedAt,
        DateTimeOffset releaseFrom,
        TimeSpan releaseInterval,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Marks an unsuccessful terminal workflow (Failed, Canceled, DependencyFailed) as Abandoned —
    /// its failure is written off and it no longer condemns dependents evaluated after the marking.
    /// Compare-and-set: returns <c>true</c> only when the workflow was in one of the three source
    /// states; any other status (including non-terminal after a concurrent resume) is a no-op
    /// returning <c>false</c>.
    /// Atomically with the transition, releases the idempotency key that created the workflow:
    /// re-enqueuing with the same fingerprint creates a fresh workflow instead of deduplicating
    /// onto the write-off. For batch enqueues the key covers the whole batch, so abandoning any
    /// member releases the fingerprint for all of them.
    /// </summary>
    Task<bool> AbandonWorkflow(
        Guid workflowId,
        string ns,
        DateTimeOffset abandonedAt,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Clears BackoffUntil and ThrottledUntil on a parked workflow so it becomes claimable by the
    /// fetch gate at once — resuming retries for <c>Requeued</c>, or re-checking the awaited
    /// outcome for <c>Waiting</c>. Clearing the throttle stamp means an operator's explicit nudge
    /// always wins over the namespace circuit breaker. Returns true only if the workflow was
    /// found, is in one of those two states, and had a non-null BackoffUntil or ThrottledUntil;
    /// false is a no-op, not an error.
    /// </summary>
    Task<bool> ClearBackoff(Guid workflowId, string ns, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fails a parked workflow (<c>Requeued</c> or <c>Waiting</c>) by operator decision. The workflow moves
    /// to <c>Failed</c> with its backoff cleared, and the parked step moves to <c>Failed</c> with
    /// <paramref name="reason"/> appended to its error history as a non-retryable entry, so the failure
    /// reads exactly like one the engine produced by giving up itself. Compare-and-set: returns the failed
    /// workflow when this call performed the transition, and <c>null</c> when it was not found or not parked
    /// (including a fetch that claimed it first) — a no-op, not an error.
    /// </summary>
    Task<WorkflowFailureInfo?> FailWorkflow(
        Guid workflowId,
        string ns,
        DateTimeOffset failedAt,
        string reason,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Queries workflow collections in a namespace with cursor-based pagination, each carrying its
    /// per-collection workflow status rollup (<see cref="WorkflowCollectionResponse.WorkflowCounts"/>).
    /// Results follow a stable, collation-defined key order (the database column collation, not
    /// necessarily ordinal); the cursor is opaque — pass the
    /// <see cref="CollectionQueryResult.NextCursor"/> from a previous page as <paramref name="cursor"/>.
    /// </summary>
    /// <param name="ns">The namespace to query.</param>
    /// <param name="pageSize">Maximum number of collections to return.</param>
    /// <param name="cursor">Exclusive lower bound on the collection key (keyset pagination).</param>
    /// <param name="keys">
    /// Annotate mode: restrict the result to these collection keys and report the keys without a
    /// collection row via <see cref="CollectionQueryResult.UnmatchedKeys"/>. Mutually exclusive with
    /// <paramref name="cursor"/> and <paramref name="failures"/> (enforced by the caller). Must already
    /// be distinct (ordinal): the caller deduplicates once, so the page size it echoes and the
    /// unmatched keys reported here describe the same set.
    /// </param>
    /// <param name="failures">
    /// Discover mode: restrict the result to collections containing at least one failed workflow,
    /// per <see cref="CollectionFailureFilter"/>. Driven from the workflow side (a
    /// partial index over the failed rows, then distinct keys) so the query stays cheap when failures are rare.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<CollectionQueryResult> GetCollections(
        string ns,
        int pageSize,
        string? cursor = null,
        IReadOnlyCollection<string>? keys = null,
        CollectionFailureFilter? failures = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets a single workflow collection by key and namespace, including head workflow statuses.
    /// This is a frontier view by contract: auxiliary workflows never appear in it and there is no
    /// rollup here — use <see cref="GetCollections"/> for health reads.
    /// </summary>
    Task<WorkflowCollectionDetailResponse?> GetCollection(
        string key,
        string ns,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets what <see cref="GetCollection"/> returns for each of <paramref name="collections"/>, in one round of
    /// queries on one database slot and from one database snapshot. A collection that does not exist has no entry.
    /// </summary>
    Task<IReadOnlyDictionary<CollectionId, WorkflowCollectionDetailResponse>> GetCollectionDetails(
        IReadOnlyCollection<CollectionId> collections,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Counts <c>Requeued</c> and active (incomplete) workflows per namespace in one
    /// <c>GROUP BY</c> served by the <c>ix_workflows_namespace_status_incomplete</c> partial
    /// index, whose leading columns are exactly what the query reads. The input to the throttle
    /// sweep's trip detection.
    /// </summary>
    Task<IReadOnlyList<NamespaceWorkflowCounts>> GetNamespaceWorkflowCounts(CancellationToken cancellationToken);

    /// <summary>
    /// Counts <c>Requeued</c> and active workflows in one namespace, excluding rows currently
    /// parked behind a future <c>throttled_until</c>. The throttle sweep's re-trip evaluation
    /// during recovery must use this variant: parked workflows are still <c>Requeued</c>, so raw
    /// counts would read as an instant re-trip and recovery could never proceed.
    /// </summary>
    Task<NamespaceWorkflowCounts> GetUnparkedNamespaceWorkflowCounts(
        string ns,
        DateTimeOffset now,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets all namespace throttle state rows. Read by the sweep's snapshot refresh and by the
    /// throttle observability endpoints.
    /// </summary>
    Task<IReadOnlyList<NamespaceThrottle>> GetNamespaceThrottles(CancellationToken cancellationToken);

    /// <summary>
    /// Inserts or fully replaces a namespace throttle state row. Only
    /// <c>NamespaceThrottleService</c> — the table's sole writer (sweep cycles and operator
    /// overrides alike), serialized by an advisory lock — may call this.
    /// </summary>
    Task UpsertNamespaceThrottle(NamespaceThrottle throttle, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a namespace throttle state row (end of the closed-state grace period).
    /// </summary>
    Task DeleteNamespaceThrottle(string ns, CancellationToken cancellationToken);

    /// <summary>
    /// Selects the <paramref name="count"/> <c>Requeued</c> workflows in the namespace with the
    /// earliest <c>backoff_until</c> (NULLS FIRST — mirroring fetch order) as canaries, excluding
    /// <paramref name="excludeWorkflowIds"/> (the outgoing canaries, on rotation). Atomically
    /// clears the selected rows' <c>throttled_until</c>: canaries probe on the normal retry
    /// schedule and are never parked, and a rotation may promote a previously parked row.
    /// Returns each canary with its requeue count recorded at selection.
    /// </summary>
    Task<IReadOnlyList<ThrottleCanary>> SelectThrottleCanaries(
        string ns,
        int count,
        IReadOnlyList<Guid> excludeWorkflowIds,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Observes the given canary workflows for progress judgment: current workflow status plus the
    /// requeue count of the current (first non-terminal) step. Workflows that no longer exist are
    /// absent from the result.
    /// </summary>
    Task<IReadOnlyList<ThrottleCanaryObservation>> GetThrottleCanaryObservations(
        IReadOnlyList<Guid> workflowIds,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Mints a mailbox, stamping its deadline as <paramref name="now"/> + <paramref name="timeout"/>.
    /// Idempotent on <c>(namespace, idempotencyKey)</c>, with a replay answered even at the collection cap; a
    /// genuinely new mailbox is refused at <paramref name="maxOpenPerCollection"/> open ones.
    /// </summary>
    Task<MailboxMintResult> MintMailbox(
        Guid mailboxId,
        string ns,
        string idempotencyKey,
        string? collectionKey,
        TimeSpan timeout,
        DateTimeOffset now,
        int maxOpenPerCollection,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Mints a whole buffered batch of mailboxes, answering every request at its own position with the verdict
    /// <see cref="MintMailbox"/> would have given it. Takes no lock and no transaction: the unique index on
    /// <c>(namespace, idempotencyKey)</c> is what serializes minters. A key named twice in one batch mints once,
    /// the repeat answered <see cref="MailboxMintResult.Existing"/> with the row the first occurrence created.
    /// The collection cap counts the batch's own fresh mints against itself, so a flush cannot overshoot
    /// <paramref name="maxOpenPerCollection"/>; replays are answered even at the cap and consume none of it.
    /// Takes no database slot — flush concurrency bounds the connections — and no retry: a failure faults every
    /// request in the batch, and callers converge by replaying their idempotency key. The other buffer flush,
    /// <see cref="BatchUpdateWorkflowsAndSteps"/>, retries because its only fallback is lease expiry and a
    /// re-executed workflow; here a retry would hold one of the few flush permits for the whole command budget
    /// while queued callers waited behind it.
    /// </summary>
    Task<MailboxMintResult[]> BatchMintMailboxes(
        IReadOnlyList<BufferedMailboxMintRequest> requests,
        int maxOpenPerCollection,
        CancellationToken cancellationToken
    );

    Task<MailboxResponse?> GetMailbox(Guid mailboxId, string ns, CancellationToken cancellationToken = default);

    /// <summary>
    /// The dashboard's read: mailboxes per collection key, newest first, at most
    /// <paramref name="limitPerCollection"/> <em>per key</em> so a busy collection cannot starve the rest. The
    /// page names the keys whose window was full. A null <paramref name="ns"/> reads every namespace.
    /// </summary>
    Task<MailboxCollectionPage> GetMailboxesForCollections(
        string? ns,
        IReadOnlyList<string> collectionKeys,
        int limitPerCollection,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Counts open mailboxes with deadlines at or before <paramref name="cutoff"/>, saturating at
    /// <paramref name="limit"/> — the gauge's input. The caller sets the cutoff back by the sweep's cadence,
    /// so a healthy engine counts zero.
    /// </summary>
    Task<long> CountOverdueOpenMailboxes(
        DateTimeOffset cutoff,
        int limit,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Reads what the rendezvous produced for a receive workflow. No lock, no write: delivery existence at the
    /// position is frozen before the receiver can first run, so every attempt re-derives the same answer.
    /// </summary>
    Task<MailboxReceiptResult> ReadMailboxReceipt(Guid workflowId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes a mailbox for deliveries. Idempotent: an already-closed mailbox is returned as it stands.
    /// </summary>
    Task<MailboxCloseResult> CloseMailbox(
        Guid mailboxId,
        string ns,
        MailboxDisposedReason reason,
        DateTimeOffset now,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Closes a whole buffered batch of mailboxes in one transaction, answering every request at its own
    /// position with the verdict <see cref="CloseMailbox"/> would have given it. Each distinct
    /// <c>(mailboxId, ns)</c> pair is locked once, in mailbox-id order, as the transaction's first act, so a
    /// close flush cannot deadlock against a concurrent enqueue or delivery flush. A mailbox named twice in one
    /// batch is closed once, the repeat answered <see cref="MailboxCloseResult.AlreadyClosed"/> with the row the
    /// first occurrence wrote.
    /// Takes no database slot — flush concurrency bounds the connections — and no retry: a failure faults every
    /// request in the batch, and callers converge by replaying the close. The other buffer flush,
    /// <see cref="BatchUpdateWorkflowsAndSteps"/>, retries because its only fallback is lease expiry and a
    /// re-executed workflow; here a retry would hold the single close permit for the whole command budget while
    /// queued callers waited behind it.
    /// </summary>
    Task<MailboxCloseResult[]> BatchCloseMailboxes(
        IReadOnlyList<BufferedMailboxCloseRequest> requests,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Loads one page of throttle park candidates: <c>Requeued</c> workflows in the namespace —
    /// excluding the current canaries — that are unparked or whose <c>throttled_until</c> elapses
    /// before <paramref name="restampCutoff"/>, together with the fields the per-stamp retry
    /// deadline clamp needs. Keyset-paginated by workflow id (<paramref name="afterWorkflowId"/>,
    /// pass <see cref="Guid.Empty"/> for the first page) so one park pass visits each row once
    /// even when a stamp is clamped below the cutoff.
    /// </summary>
    Task<IReadOnlyList<ThrottleParkCandidate>> GetThrottleParkCandidates(
        string ns,
        IReadOnlyList<Guid> excludeWorkflowIds,
        DateTimeOffset restampCutoff,
        Guid afterWorkflowId,
        int limit,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Bulk-stamps <c>throttled_until</c> on the given workflows via the unnest write pattern.
    /// Guarded per row like the lease-CAS writes: only rows still in <c>Requeued</c> at write time
    /// are stamped, so a workflow fetched by a worker between candidate load and stamp is skipped.
    /// Touches only <c>throttled_until</c> — parking is a scheduling gate, not a state transition,
    /// so <c>updated_at</c> is left alone. Returns the number of rows stamped.
    /// </summary>
    Task<int> StampThrottledUntil(
        IReadOnlyList<(Guid WorkflowId, DateTimeOffset ThrottledUntil)> stamps,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Appends one message at the next gapless position. Idempotent on <c>(mailboxId, idempotencyKey)</c>,
    /// and the lookup runs <em>before</em> the refusals: a kept message answers
    /// <see cref="MailboxDeliveryResult.Duplicate"/> even once the mailbox is closed or full. Refusals write
    /// nothing and repeat identically.
    /// </summary>
    Task<MailboxDeliveryResult> DeliverToMailbox(
        Guid mailboxId,
        string ns,
        string idempotencyKey,
        string payload,
        DateTimeOffset now,
        int maxLogLength,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Delivers a whole buffered batch of messages in one transaction, answering every request at its own
    /// position with the verdict <see cref="DeliverToMailbox"/> would have given it. Each distinct
    /// <c>(mailboxId, ns)</c> pair is locked once, in mailbox-id order, as the transaction's first act, so a
    /// delivery flush cannot deadlock against a concurrent enqueue or close flush. The idempotency lookup still
    /// runs <em>before</em> the refusals, for the whole batch at once, so a kept message replays
    /// <see cref="MailboxDeliveryResult.Duplicate"/> even on a mailbox this batch finds closed or full; a key
    /// named twice for one mailbox is appended once, the repeat answered at the first occurrence's position.
    /// Positions stay gapless and consecutive in batch-arrival order, and refusals write nothing, so a refused
    /// key stays free.
    /// Takes no database slot — flush concurrency bounds the connections — and no retry: a failure faults every
    /// request in the batch, and callers converge by replaying their idempotency key. The other buffer flush,
    /// <see cref="BatchUpdateWorkflowsAndSteps"/>, retries because its only fallback is lease expiry and a
    /// re-executed workflow; here a retry would hold one of the two delivery permits for the whole command
    /// budget while queued callers waited behind it.
    /// </summary>
    Task<MailboxDeliveryResult[]> BatchDeliverToMailboxes(
        IReadOnlyList<BufferedMailboxDeliveryRequest> requests,
        int maxLogLength,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Releases the next recovery cohort in a namespace: the <paramref name="cohortSize"/>
    /// oldest-created workflows still parked (<c>Requeued</c> with <c>throttled_until</c> in the
    /// future) get <c>throttled_until = now + random() * smear</c> — a jittered smear rather than
    /// a NULL-clear, so a released horde spreads across the poll window instead of hitting one
    /// fetch cycle. Returns the number of workflows released — a lower bound, not a census: the
    /// cohort is claimed <c>FOR UPDATE SKIP LOCKED</c>, so a parked row locked by a concurrent
    /// writer is skipped and left parked. A short cohort therefore proves nothing about the
    /// parked population; only an empty one means there was nothing left to release.
    /// </summary>
    Task<int> ReleaseThrottledCohort(
        string ns,
        int cohortSize,
        DateTimeOffset now,
        TimeSpan smear,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Clears every non-null <c>throttled_until</c> in the namespace. Runs during a cleared
    /// breaker's grace period to release stragglers parked by replicas holding a stale
    /// tripped-breaker snapshot. Returns the number of rows cleared.
    /// </summary>
    Task<int> ClearNamespaceThrottledUntil(string ns, CancellationToken cancellationToken);

    /// <summary>
    /// Closes up to <paramref name="batchSize"/> overdue mailboxes, one <c>FOR UPDATE SKIP LOCKED</c>-claimed
    /// transaction each, running exactly the routine <see cref="CloseMailbox"/> runs. A close that throws is
    /// contained to its own mailbox rather than abandoning the deadline-ordered batch.
    /// </summary>
    Task<MailboxSweepResult> SweepOverdueMailboxes(
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken = default
    );
}
