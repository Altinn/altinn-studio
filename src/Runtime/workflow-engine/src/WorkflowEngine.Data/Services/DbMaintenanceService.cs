using System.Data;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Models;
using WorkflowEngine.Models.Extensions;
using WorkflowEngine.Resilience;
using WorkflowEngine.Resilience.Extensions;
using WorkflowEngine.Telemetry;
using WorkflowEngine.Telemetry.Extensions;

// CA5394: retention jitter only spreads load, so a non-cryptographic source is the right tool.
#pragma warning disable CA5394

namespace WorkflowEngine.Data.Services;

internal sealed class DbMaintenanceService(
    ILogger<DbMaintenanceService> logger,
    TimeProvider timeProvider,
    NpgsqlDataSource dataSource,
    IOptions<EngineSettings> options,
    IConcurrencyLimiter concurrencyLimiter
) : BackgroundService
{
    private static readonly TimeSpan _fallbackInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Backoff strategy used when database operations fail. Exponential from 1s up to 2min.
    /// </summary>
    private static readonly RetryStrategy _databaseBackoff = RetryStrategy.Exponential(
        baseInterval: TimeSpan.FromSeconds(1),
        maxDelay: TimeSpan.FromMinutes(2)
    );

    /// <summary>
    /// When retention last swept, or <c>null</c> until the first maintenance iteration anchors it.
    /// Anchoring at a random point inside the retention interval - rather than at
    /// <see cref="DateTimeOffset.MinValue"/>, which is immediately due - keeps a start from
    /// scheduling a full drain on top of the requests the fresh instance is about to serve, and
    /// de-synchronizes the replicas of a rollout that all start at once. The check is only evaluated
    /// once per maintenance iteration, so the first sweep lands within one retention interval plus
    /// one <see cref="EngineSettings.MaintenanceInterval"/> of startup.
    /// </summary>
    private DateTimeOffset? _lastRetentionRun;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.StartingUp();

        int consecutiveFailures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            using var activity = Metrics.Source.StartActivity("DbMaintenanceService.Run");
            activity?.DontRecord();

            try
            {
                var now = timeProvider.GetUtcNow();
                var settings = options.Value;

                _lastRetentionRun ??= now - RandomStartupOffset(settings.Retention.Interval);

                if (now - _lastRetentionRun >= settings.Retention.Interval)
                {
                    _lastRetentionRun = now;
                    await PurgeExpiredWorkflows(now, settings.Retention, stoppingToken);
                    await PurgeExpiredMailboxes(now, settings.Retention, stoppingToken);
                }

                await FailPoisonedWorkflows(now, settings, stoppingToken);
                await ReclaimStaleWorkflows(now, settings, stoppingToken);
                await RecoverDependencyResolvedWorkflows(now, stoppingToken);

                consecutiveFailures = 0;
                Metrics.SetMaintenanceConsecutiveFailures(0);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                Metrics.SetMaintenanceConsecutiveFailures(consecutiveFailures);
                Metrics.Errors.Add(1, (TelemetryAttributes.Operation, "db_maintenance"));
                activity?.Errored(ex);

                var delay = _databaseBackoff.CalculateDelay(consecutiveFailures);
                logger.MaintenanceFailed(consecutiveFailures, delay, ex.Message, ex);

                await Task.Delay(delay, timeProvider, stoppingToken);
                continue;
            }

            var interval = options.Value.MaintenanceInterval;
            await Task.Delay(interval > TimeSpan.Zero ? interval : _fallbackInterval, timeProvider, stoppingToken);
        }

        logger.ShuttingDown();
    }

    /// <summary>
    /// A uniformly random offset in <c>[0, interval)</c>, used to place the first retention sweep
    /// somewhere inside the interval instead of at startup.
    /// </summary>
    private static TimeSpan RandomStartupOffset(TimeSpan interval) =>
        interval <= TimeSpan.Zero ? TimeSpan.Zero : Random.Shared.NextDouble() * interval;

    internal async Task PurgeExpiredWorkflows(DateTimeOffset now, RetentionSettings settings, CancellationToken ct)
    {
        using var activity = Metrics.Source.StartActivity("DbMaintenanceService.PurgeExpiredWorkflows");

        var cutoff = now - settings.RetentionPeriod;
        var totalDeletedWorkflows = 0;

        // Bounded by the batch emptying rather than coming back short, so a zero batch size ends the loop.
        int deleted;
        do
        {
            using (await concurrencyLimiter.AcquireDbSlot(cancellationToken: ct))
            {
                deleted = await PurgeExpiredWorkflowBatch(now, cutoff, settings.BatchSize, ct);
                totalDeletedWorkflows += deleted;
            }
        } while (deleted > 0 && deleted >= settings.BatchSize);

        if (totalDeletedWorkflows > 0)
            logger.RetentionDeletedWorkflows(totalDeletedWorkflows);

        // Clean up orphaned idempotency keys whose workflows have all been deleted.
        int deletedKeys;
        using (await concurrencyLimiter.AcquireDbSlot(cancellationToken: ct))
        {
            await using var keyCmd = dataSource.CreateCommand(Sql.DeleteOrphanedIdempotencyKeys);
            keyCmd.Parameters.AddWithValue("cutoff", cutoff);

            deletedKeys = await keyCmd.ExecuteNonQueryAsync(ct);
            if (deletedKeys > 0)
                logger.RetentionDeletedKeys(deletedKeys);
        }

        // Refresh query planner statistics after bulk deletes so index/scan choices stay optimal.
        if (totalDeletedWorkflows > 0 || deletedKeys > 0)
        {
            using (await concurrencyLimiter.AcquireDbSlot(cancellationToken: ct))
            {
                await using var analyzeCmd = dataSource.CreateCommand(
                    "ANALYZE engine.workflows, engine.steps, engine.workflow_dependency, engine.workflow_collections, engine.idempotency_keys"
                );
                await analyzeCmd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private async Task<int> PurgeExpiredWorkflowBatch(
        DateTimeOffset now,
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken ct
    )
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // Discover candidate collection keys without locking workflows first. Enqueue locks the
        // collection before adding dependencies to heads; taking workflow locks first here would
        // invert that order and could deadlock with a concurrent enqueue.
        var candidates = await SelectExpiredWorkflowCandidates(conn, tx, cutoff, batchSize, ct);
        if (candidates.Count == 0)
        {
            await tx.CommitAsync(ct);
            return 0;
        }

        var collectionKeys = new List<(string Key, string Namespace)>();
        foreach (var candidate in candidates)
        {
            if (candidate.CollectionKey is { } collectionKey)
            {
                collectionKeys.Add((collectionKey, candidate.Namespace));
            }
        }

        var distinctCollectionKeys = collectionKeys
            .Distinct()
            .OrderBy(collection => collection.Key)
            .ThenBy(collection => collection.Namespace)
            .ToArray();

        await LockWorkflowCollections(conn, tx, distinctCollectionKeys, ct);

        var deletedWorkflows = await DeleteExpiredWorkflows(
            conn,
            tx,
            [.. candidates.Select(candidate => candidate.Id)],
            cutoff,
            ct
        );
        if (deletedWorkflows.Count == 0)
        {
            await tx.CommitAsync(ct);
            return 0;
        }

        await PruneWorkflowCollectionHeads(conn, tx, deletedWorkflows, now, ct);
        await DeleteUnreferencedWorkflowCollections(conn, tx, distinctCollectionKeys, ct);

        await tx.CommitAsync(ct);
        return deletedWorkflows.Count;
    }

    private static async Task<List<WorkflowPurgeCandidate>> SelectExpiredWorkflowCandidates(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken ct
    )
    {
        await using var cmd = new NpgsqlCommand(Sql.SelectExpiredWorkflowCandidatesCommand, conn, tx);
        cmd.Parameters.AddWithValue("cutoff", cutoff);
        cmd.Parameters.AddWithValue("batchSize", batchSize);

        var candidates = new List<WorkflowPurgeCandidate>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
#pragma warning disable CA1849, S6966
            var id = reader.GetFieldValue<Guid>(0);
            var collectionKey = reader.IsDBNull(1) ? null : reader.GetFieldValue<string>(1);
            var ns = reader.GetFieldValue<string>(2);
#pragma warning restore CA1849, S6966
            candidates.Add(new WorkflowPurgeCandidate(id, collectionKey, ns));
        }

        return candidates;
    }

    private static async Task LockWorkflowCollections(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        (string Key, string Namespace)[] collectionKeys,
        CancellationToken ct
    )
    {
        if (collectionKeys.Length == 0)
        {
            return;
        }

        var (keys, namespaces) = collectionKeys.Unzip();
        await using var cmd = new NpgsqlCommand(Sql.LockWorkflowCollectionsCommand, conn, tx);
        cmd.Parameters.AddWithValue("keys", keys);
        cmd.Parameters.AddWithValue("namespaces", namespaces);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<DeletedWorkflow>> DeleteExpiredWorkflows(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid[] candidateIds,
        DateTimeOffset cutoff,
        CancellationToken ct
    )
    {
        await using var cmd = new NpgsqlCommand(Sql.DeleteExpiredWorkflowsCommand, conn, tx);
        cmd.Parameters.AddWithValue("workflowIds", candidateIds);
        cmd.Parameters.AddWithValue("cutoff", cutoff);

        var deletedWorkflows = new List<DeletedWorkflow>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
#pragma warning disable CA1849, S6966
            var id = reader.GetFieldValue<Guid>(0);
            var collectionKey = reader.IsDBNull(1) ? null : reader.GetFieldValue<string>(1);
            var ns = reader.GetFieldValue<string>(2);
#pragma warning restore CA1849, S6966
            deletedWorkflows.Add(new DeletedWorkflow(id, collectionKey, ns));
        }

        return deletedWorkflows;
    }

    private static async Task PruneWorkflowCollectionHeads(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        List<DeletedWorkflow> deletedWorkflows,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        var collectionDeletes = new List<(string Key, string Namespace, Guid Id)>();
        foreach (var workflow in deletedWorkflows)
        {
            if (workflow.CollectionKey is { } collectionKey)
            {
                collectionDeletes.Add((collectionKey, workflow.Namespace, workflow.Id));
            }
        }

        if (collectionDeletes.Count == 0)
            return;

        var (keys, namespaces, workflowIds) = collectionDeletes.ToArray().Unzip();
        await using var cmd = new NpgsqlCommand(Sql.PruneWorkflowCollectionHeadsCommand, conn, tx);
        cmd.Parameters.AddWithValue("keys", keys);
        cmd.Parameters.AddWithValue("namespaces", namespaces);
        cmd.Parameters.AddWithValue("workflowIds", workflowIds);
        cmd.Parameters.AddWithValue("now", now);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task DeleteUnreferencedWorkflowCollections(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        (string Key, string Namespace)[] collectionKeys,
        CancellationToken ct
    )
    {
        if (collectionKeys.Length == 0)
            return;

        var (keys, namespaces) = collectionKeys.Unzip();
        await using var cmd = new NpgsqlCommand(Sql.DeleteUnreferencedWorkflowCollectionsCommand, conn, tx);
        cmd.Parameters.AddWithValue("keys", keys);
        cmd.Parameters.AddWithValue("namespaces", namespaces);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    private sealed record WorkflowPurgeCandidate(Guid Id, string? CollectionKey, string Namespace);

    private sealed record DeletedWorkflow(Guid Id, string? CollectionKey, string Namespace);

    /// <summary>
    /// Purges closed mailboxes past the retention cutoff, with their deliveries and registrations. Children
    /// first — the schema's <c>ON DELETE RESTRICT</c> enforces the order. Receive workflows purge
    /// independently under the workflow sweep, which is why <c>workflow_id</c> carries no foreign key.
    /// </summary>
    internal async Task PurgeExpiredMailboxes(DateTimeOffset now, RetentionSettings settings, CancellationToken ct)
    {
        using var activity = Metrics.Source.StartActivity("DbMaintenanceService.PurgeExpiredMailboxes");

        var cutoff = now - settings.RetentionPeriod;
        var totalPurged = 0;

        // Bounded by the batch emptying rather than coming back short, so a zero batch size ends the loop.
        int purged;
        do
        {
            using (await concurrencyLimiter.AcquireDbSlot(cancellationToken: ct))
            {
                purged = await PurgeExpiredMailboxBatch(cutoff, settings.BatchSize, ct);
                totalPurged += purged;
            }
        } while (purged > 0 && purged >= settings.BatchSize);

        if (totalPurged > 0)
            logger.RetentionDeletedMailboxes(totalPurged);
    }

    private async Task<int> PurgeExpiredMailboxBatch(DateTimeOffset cutoff, int batchSize, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // SKIP LOCKED leaves a mailbox another pod holds alone — and the claim holds the row, so nothing can
        // begin against a mailbox on its way out.
        List<Guid> candidates = [];
        await using (var selectCmd = new NpgsqlCommand(Sql.SelectExpiredMailboxCandidatesCommand, conn, tx))
        {
            selectCmd.Parameters.AddWithValue("cutoff", cutoff);
            selectCmd.Parameters.AddWithValue("batchSize", batchSize);

            await using var reader = await selectCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
#pragma warning disable CA1849, S6966 // The row is already buffered
                candidates.Add(reader.GetFieldValue<Guid>(0));
#pragma warning restore CA1849, S6966
            }
        }

        if (candidates.Count == 0)
        {
            await tx.CommitAsync(ct);
            return 0;
        }

        var mailboxIds = candidates.ToArray();

        await using (var childrenCmd = new NpgsqlCommand(Sql.DeleteExpiredMailboxChildrenCommand, conn, tx))
        {
            childrenCmd.Parameters.AddWithValue("mailboxIds", mailboxIds);
            await childrenCmd.ExecuteNonQueryAsync(ct);
        }

        int deleted;
        await using (var mailboxCmd = new NpgsqlCommand(Sql.DeleteExpiredMailboxesCommand, conn, tx))
        {
            mailboxCmd.Parameters.AddWithValue("mailboxIds", mailboxIds);
            deleted = await mailboxCmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>
    /// What the step of a poisoned workflow is told when the engine fails it.
    /// </summary>
    internal const string WorkerLostMessage =
        "The engine failed the workflow: the worker that ran this step stopped responding on every attempt the "
        + "engine allows. The step may have run in part.";

    /// <summary>
    /// The error the step a poisoned workflow was on gets, as the one-entry array the sweep appends to the step's
    /// error history.
    /// </summary>
    internal static NpgsqlParameter WorkerLostErrorEntry(DateTimeOffset failedAt) =>
        new("errorEntry", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(
                new[]
                {
                    new ErrorEntry(
                        failedAt,
                        WorkerLostMessage,
                        HttpStatusCode: null,
                        WasRetryable: false,
                        ErrorEntry.WorkerLostErrorType
                    ),
                },
                JsonOptions.Default
            ),
        };

    /// <summary>
    /// Finalizes poisoned workflows — rows that have exceeded <see cref="EngineSettings.MaxReclaimCount"/>
    /// and whose heartbeat is stale — and clears LeaseToken. A worker saves a step's result before the
    /// workflow's, so a workflow whose worker stopped between the two is settled on what its steps say:
    /// <see cref="PersistentItemStatus.Completed"/> when every step completed, and
    /// <see cref="PersistentItemStatus.Failed"/> with the step's own error when a step had failed. Any other
    /// workflow is marked <see cref="PersistentItemStatus.Failed"/>, and the step it was on is marked Failed
    /// with it, with an error that says the engine gave the workflow up. Idempotent across concurrent sweeps
    /// from multiple pods: a zombie worker that completes the row before this sweep lands will transition it
    /// out of Processing, causing the WHERE clause to skip it.
    /// </summary>
    internal async Task FailPoisonedWorkflows(DateTimeOffset now, EngineSettings settings, CancellationToken ct)
    {
        using var activity = Metrics.Source.StartActivity("DbMaintenanceService.FailPoisonedWorkflows");

        var staleDeadline = now - settings.StaleWorkflowThreshold;

        // Bucketed by namespace and head directive so poisoned finalization feeds the same
        // dimensions as the execution failure paths: an auxiliary (is_head = false) workflow that dies
        // poisoned gates nothing and is otherwise silent, so it must reach the "false" failure alert.
        var failedByTags = new Dictionary<(string Namespace, string IsHead, string Reason), int>();
        int failed = 0;
        int completed = 0;
        int failedOnSavedStep = 0;
        using (await concurrencyLimiter.AcquireDbSlot(cancellationToken: ct))
        {
            await using var conn = await dataSource.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            Dictionary<Guid, (string Namespace, string IsHead)> poisoned = [];
            await using (var cmd = new NpgsqlCommand(Sql.FailPoisonedWorkflows, conn, tx))
            {
                cmd.Parameters.AddWithValue("now", now);
                cmd.Parameters.AddWithValue("staleDeadline", staleDeadline);
                cmd.Parameters.AddWithValue("maxReclaimCount", settings.MaxReclaimCount);

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    string ns = reader.GetString(1);
                    bool? isHead = await reader.IsDBNullAsync(2, ct) ? null : reader.GetBoolean(2);
                    poisoned[reader.GetGuid(0)] = (ns, WorkflowExtensions.IsHeadTagValue(isHead));
                }
            }

            // Before the settling below, which fails the step this marks: a failed step no longer counts as unfinished.
            await MarkFirstUnfinishedStepsInterrupted(conn, tx, [.. poisoned.Keys], now, ct);

            if (poisoned.Count > 0)
            {
                await using var cmd = new NpgsqlCommand(Sql.SettlePoisonedWorkflowsCommand, conn, tx);
                cmd.Parameters.AddWithValue("workflowIds", poisoned.Keys.ToArray());
                cmd.Parameters.AddWithValue("now", now);
                cmd.Parameters.Add(WorkerLostErrorEntry(now));

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    if (reader.GetBoolean(1))
                    {
                        completed++;
                        continue;
                    }

                    (string ns, string isHeadTag) = poisoned[reader.GetGuid(0)];
                    bool stepHadFailed = reader.GetBoolean(2);
                    var tags = (ns, isHeadTag, stepHadFailed ? "execution" : "poisoned");
                    failedByTags[tags] = failedByTags.GetValueOrDefault(tags) + 1;
                    if (stepHadFailed)
                        failedOnSavedStep++;
                    else
                        failed++;
                }
            }

            await tx.CommitAsync(ct);
        }

        foreach (((string ns, string isHeadTag, string reason), int count) in failedByTags)
        {
            Metrics.WorkflowsFailed.Add(
                count,
                (TelemetryAttributes.Reason, reason),
                (TelemetryAttributes.WorkflowIsHead, isHeadTag),
                (TelemetryAttributes.Namespace, ns)
            );
        }

        if (completed > 0)
            Metrics.WorkflowsSucceeded.Add(completed);

        if (failed > 0)
            logger.FailedPoisonedWorkflows(failed);

        if (completed > 0 || failedOnSavedStep > 0)
            logger.SettledPoisonedWorkflowsOnSavedSteps(completed, failedOnSavedStep);
    }

    /// <summary>
    /// Reclaims stale <see cref="PersistentItemStatus.Processing"/> rows whose owning worker has
    /// gone silent, by resetting them to <see cref="PersistentItemStatus.Enqueued"/> and bumping
    /// ReclaimCount. The next fetch cycle picks them up like any enqueued workflow.
    /// Idempotent: rows already reclaimed (no longer Processing) are skipped.
    /// </summary>
    internal async Task ReclaimStaleWorkflows(DateTimeOffset now, EngineSettings settings, CancellationToken ct)
    {
        using var activity = Metrics.Source.StartActivity("DbMaintenanceService.ReclaimStaleWorkflows");

        var staleDeadline = now - settings.StaleWorkflowThreshold;

        int reclaimed;
        using (await concurrencyLimiter.AcquireDbSlot(cancellationToken: ct))
        {
            await using var conn = await dataSource.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            List<Guid> reclaimedIds = [];
            await using (var cmd = new NpgsqlCommand(Sql.ReclaimStaleWorkflows, conn, tx))
            {
                cmd.Parameters.AddWithValue("now", now);
                cmd.Parameters.AddWithValue("staleDeadline", staleDeadline);
                cmd.Parameters.AddWithValue("maxReclaimCount", settings.MaxReclaimCount);

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    reclaimedIds.Add(reader.GetGuid(0));
                }
            }

            await MarkFirstUnfinishedStepsInterrupted(conn, tx, reclaimedIds, now, ct);
            await tx.CommitAsync(ct);
            reclaimed = reclaimedIds.Count;
        }

        if (reclaimed > 0)
        {
            Metrics.WorkflowsReclaimed.Add(reclaimed);
            logger.ReclaimedStaleWorkflows(reclaimed);
        }
    }

    private static async Task MarkFirstUnfinishedStepsInterrupted(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        List<Guid> workflowIds,
        DateTimeOffset now,
        CancellationToken ct
    )
    {
        if (workflowIds.Count == 0)
        {
            return;
        }

        await using var cmd = new NpgsqlCommand(Sql.MarkFirstUnfinishedStepsInterruptedCommand, conn, tx);
        cmd.Parameters.AddWithValue("workflowIds", workflowIds.ToArray());
        cmd.Parameters.AddWithValue("now", now);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Re-enqueues workflows stuck in <see cref="PersistentItemStatus.DependencyFailed"/> whose
    /// dependencies have since all reached <see cref="PersistentItemStatus.Completed"/>. The status
    /// is purely derived — a workflow lands there because a dependency was in a failed state when it
    /// was evaluated — so once every dependency completes (typically after the upstream was resumed
    /// without cascade) the original reason no longer holds and the workflow should run.
    /// A still-Canceled, still-Failed or Abandoned dependency keeps the workflow parked: a default
    /// dependency edge requires the upstream to <em>succeed</em>, and abandoning a workflow writes off
    /// its failure without ever satisfying that requirement — only an actual Completed does. (Abandoned
    /// differs from the others at <em>evaluation</em> time instead: it does not condemn dependents that
    /// have not yet been evaluated.) Deep chains heal one layer per sweep as each intermediate
    /// completes. Idempotent: re-enqueued rows no longer match the predicate.
    /// </summary>
    internal async Task RecoverDependencyResolvedWorkflows(DateTimeOffset now, CancellationToken ct)
    {
        using var activity = Metrics.Source.StartActivity("DbMaintenanceService.RecoverDependencyResolvedWorkflows");

        int recovered;
        using (await concurrencyLimiter.AcquireDbSlot(cancellationToken: ct))
        {
            await using var cmd = dataSource.CreateCommand(Sql.RecoverDependencyResolvedWorkflows);
            cmd.Parameters.AddWithValue("now", now);

            recovered = await cmd.ExecuteNonQueryAsync(ct);
        }

        if (recovered > 0)
        {
            Metrics.WorkflowsDependencyRecovered.Add(recovered);
            logger.RecoveredDependencyResolvedWorkflows(recovered);
        }
    }

    internal static class Sql
    {
        // Status lists interpolated as literals below all come from PersistentItemStatusMap's SQL
        // constants (test-pinned to the map properties) so the candidate SELECT, the DELETE, and
        // the ix_workflows_updated_at partial index filter (see EngineDbContext) can never
        // disagree about which statuses are terminal. Consts keep the command texts compile-time
        // constant, which CA2100 requires of raw SQL.
        private const string FinishedStatuses = PersistentItemStatusMap.FinishedSqlList;

        private const string IncompleteStatuses = PersistentItemStatusMap.IncompleteSqlList;

        internal const string SelectExpiredWorkflowCandidatesCommand = $"""
            SELECT w.id, w.collection_key, w.namespace
            FROM engine.workflows w
            WHERE w.id IN (
                SELECT candidate.id
                FROM engine.workflows candidate
                WHERE candidate.status IN ({FinishedStatuses})
                  AND candidate.updated_at < @cutoff
                  AND NOT EXISTS (
                      SELECT 1 FROM engine.workflow_dependency dep
                      JOIN engine.workflows d ON dep.workflow_id = d.id
                      WHERE dep.depends_on_workflow_id = candidate.id
                        AND (d.status IN ({IncompleteStatuses}) OR d.updated_at >= @cutoff)
                  )
                  AND NOT EXISTS (
                      SELECT 1 FROM engine.workflow_link lnk
                      JOIN engine.workflows l ON lnk.workflow_id = l.id
                      WHERE lnk.linked_workflow_id = candidate.id
                        AND (l.status IN ({IncompleteStatuses}) OR l.updated_at >= @cutoff)
                  )
                LIMIT @batchSize
            )
            LIMIT @batchSize
            """;

        internal const string LockWorkflowCollectionsCommand = """
            SELECT wc.key, wc.namespace
            FROM unnest(@keys, @namespaces) AS t(key, namespace)
            JOIN engine.workflow_collections wc USING (key, namespace)
            ORDER BY wc.key, wc.namespace
            FOR UPDATE
            """;

        internal const string PruneWorkflowCollectionHeadsCommand = """
            WITH deleted AS (
                SELECT key, namespace, array_agg(workflow_id) AS workflow_ids
                FROM unnest(@keys, @namespaces, @workflowIds) AS t(key, namespace, workflow_id)
                GROUP BY key, namespace
            )
            UPDATE engine.workflow_collections AS wc
            SET heads = ARRAY(
                    SELECT head
                    FROM unnest(wc.heads) AS heads(head)
                    WHERE NOT (head = ANY(deleted.workflow_ids))
                ),
                updated_at = @now
            FROM deleted
            WHERE wc.key = deleted.key
              AND wc.namespace = deleted.namespace
              AND wc.heads && deleted.workflow_ids
            """;

        internal const string DeleteUnreferencedWorkflowCollectionsCommand = """
            DELETE FROM engine.workflow_collections AS wc
            USING unnest(@keys, @namespaces) AS t(key, namespace)
            WHERE wc.key = t.key
              AND wc.namespace = t.namespace
              AND NOT EXISTS (
                  SELECT 1
                  FROM engine.workflows w
                  WHERE w.collection_key = wc.key
                    AND w.namespace = wc.namespace
              )
            """;

        internal const string DeleteExpiredWorkflowsCommand = $"""
            DELETE FROM engine.workflows
            WHERE id IN (
                SELECT w.id
                FROM engine.workflows w
                WHERE w.id = ANY(@workflowIds)
                  AND w.status IN ({FinishedStatuses})
                  AND w.updated_at < @cutoff
                  AND NOT EXISTS (
                      SELECT 1 FROM engine.workflow_dependency dep
                      JOIN engine.workflows d ON dep.workflow_id = d.id
                      WHERE dep.depends_on_workflow_id = w.id
                        AND (d.status IN ({IncompleteStatuses}) OR d.updated_at >= @cutoff)
                  )
                  AND NOT EXISTS (
                      SELECT 1 FROM engine.workflow_link lnk
                      JOIN engine.workflows l ON lnk.workflow_id = l.id
                      WHERE lnk.linked_workflow_id = w.id
                        AND (l.status IN ({IncompleteStatuses}) OR l.updated_at >= @cutoff)
                  )
                FOR UPDATE SKIP LOCKED
            )
            RETURNING id, collection_key, namespace
            """;

        internal const string SelectExpiredMailboxCandidatesCommand = $"""
            SELECT m.id
            FROM engine.mailboxes m
            WHERE m.status = '{MailboxStatusMap.Disposed}'
              AND m.disposed_at < @cutoff
            ORDER BY m.disposed_at
            LIMIT @batchSize
            FOR UPDATE SKIP LOCKED
            """;

        // One statement for both child tables: there is no order between them, and two statements would
        // invite one.
        internal const string DeleteExpiredMailboxChildrenCommand = """
            WITH purged_deliveries AS (
                DELETE FROM engine.mailbox_deliveries
                WHERE mailbox_id = ANY(@mailboxIds)
            )
            DELETE FROM engine.mailbox_receivers
            WHERE mailbox_id = ANY(@mailboxIds)
            """;

        internal const string DeleteExpiredMailboxesCommand = """
            DELETE FROM engine.mailboxes
            WHERE id = ANY(@mailboxIds)
            """;

        internal const string DeleteOrphanedIdempotencyKeys = """
            DELETE FROM engine.idempotency_keys
            WHERE created_at < @cutoff
              AND NOT EXISTS (
                  SELECT 1 FROM engine.workflows w
                  WHERE w.id = ANY(workflow_ids)
              )
            """;

        internal const string FailPoisonedWorkflows = $"""
            UPDATE engine.workflows
            SET status = {PersistentItemStatusMap.FailedSqlLiteral},
                updated_at = @now,
                heartbeat_at = NULL,
                lease_token = NULL
            WHERE status = {PersistentItemStatusMap.ProcessingSqlLiteral}
              AND heartbeat_at IS NOT NULL
              AND heartbeat_at < @staleDeadline
              AND reclaim_count >= @maxReclaimCount
            RETURNING id, namespace, is_head
            """;

        // A worker saves a step's result in one write and the workflow's status in the next. A workflow whose worker
        // stopped between the two holds its outcome in its steps, and gets the status its worker would have given it:
        // Completed when every step completed, Failed when a step failed, with that step and its error left as they
        // are. This runs as its own statement after FailPoisonedWorkflows locked the rows, in the same transaction, so
        // under read committed it sees every step result that committed before them; a later one fails its lease check.
        //
        // In any other workflow the step it was on fails with it, with an error that says why, as when a parked
        // workflow is failed by hand. A Failed workflow is then always one with a failed step, which is what the
        // failure groups, the bulk resume and a collection's latest failure read. Steps run in order, so the step it
        // was on is the first that has not completed. A step that never wrote back holds JSON null in error_history.
        internal const string SettlePoisonedWorkflowsCommand = $"""
            WITH poisoned AS MATERIALIZED (
                SELECT w.id,
                       NOT EXISTS (
                           SELECT 1 FROM engine.steps c
                           WHERE c.job_id = w.id AND c.status <> {PersistentItemStatusMap.CompletedSqlLiteral}
                       ) AS all_completed,
                       EXISTS (
                           SELECT 1 FROM engine.steps f
                           WHERE f.job_id = w.id AND f.status = {PersistentItemStatusMap.FailedSqlLiteral}
                       ) AS step_had_failed
                FROM engine.workflows w
                WHERE w.id = ANY(@workflowIds)
            ),
            completed_workflows AS (
                UPDATE engine.workflows w
                SET status = {PersistentItemStatusMap.CompletedSqlLiteral}
                FROM poisoned p
                WHERE w.id = p.id AND p.all_completed
            ),
            failed_steps AS (
                UPDATE engine.steps s
                SET status = {PersistentItemStatusMap.FailedSqlLiteral},
                    error_history = CASE
                                        WHEN jsonb_typeof(s.error_history) = 'array' THEN s.error_history
                                        ELSE '[]'::jsonb
                                    END || @errorEntry,
                    updated_at = @now
                WHERE s.id IN (
                    SELECT DISTINCT ON (c.job_id) c.id
                    FROM engine.steps c
                    JOIN poisoned p ON p.id = c.job_id
                    WHERE c.status <> {PersistentItemStatusMap.CompletedSqlLiteral}
                      AND NOT p.step_had_failed
                    ORDER BY c.job_id, c.processing_order
                )
            )
            SELECT id, all_completed, step_had_failed FROM poisoned
            """;

        // execution_started_at is cleared with the lease: the dead attempt is over, and a workflow
        // back in Enqueued never carries a stamp (same rule as resume and dependency recovery).
        internal const string ReclaimStaleWorkflows = $"""
            UPDATE engine.workflows
            SET status = {PersistentItemStatusMap.EnqueuedSqlLiteral},
                updated_at = @now,
                heartbeat_at = NULL,
                lease_token = NULL,
                execution_started_at = NULL,
                reclaim_count = reclaim_count + 1
            WHERE status = {PersistentItemStatusMap.ProcessingSqlLiteral}
              AND heartbeat_at IS NOT NULL
              AND heartbeat_at < @staleDeadline
              AND reclaim_count < @maxReclaimCount
            RETURNING id
            """;

        // A reclaimed worker's in-flight step is its workflow's first unfinished one, because each step's result is
        // written back, lease-fenced, before the next starts. This runs as its own statement after the sweep's UPDATE
        // locked the rows, so under read committed it sees every write-back that committed before them; a later one
        // fails its lease check. Not by status: the write that marks a step Processing is best-effort.
        internal const string MarkFirstUnfinishedStepsInterruptedCommand = $"""
            UPDATE engine.steps s
            SET interrupted_at = @now
            FROM (
                SELECT DISTINCT ON (u.job_id) u.id
                FROM engine.steps u
                WHERE u.job_id = ANY(@workflowIds)
                  AND u.status NOT IN ({PersistentItemStatusMap.FinishedSqlList})
                ORDER BY u.job_id, u.processing_order
            ) AS in_flight
            WHERE s.id = in_flight.id
            """;

        // Reset matches the resume path's column set (LeaseToken cleared to preserve the
        // "NOT NULL iff Processing" invariant). Steps are left untouched: a DependencyFailed
        // workflow short-circuits before its steps run, and an interrupted_at that a reclaim left
        // must survive for the step's next attempt.
        internal static readonly string RecoverDependencyResolvedWorkflows = $"""
            UPDATE engine.workflows w
            SET status = {(int)PersistentItemStatus.Enqueued},
                cancellation_requested_at = NULL,
                backoff_until = NULL,
                heartbeat_at = NULL,
                lease_token = NULL,
                execution_started_at = NULL,
                reclaim_count = 0,
                updated_at = @now
            WHERE w.status = {(int)PersistentItemStatus.DependencyFailed}
              AND EXISTS (
                  SELECT 1 FROM engine.workflow_dependency wd
                  WHERE wd.workflow_id = w.id
              )
              AND NOT EXISTS (
                  SELECT 1 FROM engine.workflow_dependency wd
                  JOIN engine.workflows dep ON dep.id = wd.depends_on_workflow_id
                  WHERE wd.workflow_id = w.id
                    AND dep.status <> {(int)PersistentItemStatus.Completed}
              )
            """;
    }
}

internal static partial class DbMaintenanceServiceLogs
{
    [LoggerMessage(LogLevel.Information, "DbMaintenanceService starting")]
    internal static partial void StartingUp(this ILogger<DbMaintenanceService> logger);

    [LoggerMessage(
        LogLevel.Error,
        "Database maintenance failed (attempt {ConsecutiveFailures}, backing off {Delay}): {ErrorMessage}"
    )]
    internal static partial void MaintenanceFailed(
        this ILogger<DbMaintenanceService> logger,
        int consecutiveFailures,
        TimeSpan delay,
        string errorMessage,
        Exception ex
    );

    [LoggerMessage(LogLevel.Information, "DbMaintenanceService shutting down")]
    internal static partial void ShuttingDown(this ILogger<DbMaintenanceService> logger);

    [LoggerMessage(LogLevel.Information, "Retention: deleted {Count} terminal workflow(s)")]
    internal static partial void RetentionDeletedWorkflows(this ILogger<DbMaintenanceService> logger, int count);

    [LoggerMessage(LogLevel.Information, "Retention: deleted {Count} orphaned idempotency key(s)")]
    internal static partial void RetentionDeletedKeys(this ILogger<DbMaintenanceService> logger, int count);

    [LoggerMessage(
        LogLevel.Information,
        "Retention: deleted {Count} closed mailbox(es) with their deliveries and receiver registrations"
    )]
    internal static partial void RetentionDeletedMailboxes(this ILogger<DbMaintenanceService> logger, int count);

    [LoggerMessage(LogLevel.Warning, "Reclaimed {Count} stale workflows from crashed/unresponsive workers")]
    internal static partial void ReclaimedStaleWorkflows(this ILogger<DbMaintenanceService> logger, int count);

    [LoggerMessage(
        LogLevel.Information,
        "Recovered {Count} dependency-failed workflow(s) whose dependencies have since completed"
    )]
    internal static partial void RecoveredDependencyResolvedWorkflows(
        this ILogger<DbMaintenanceService> logger,
        int count
    );

    [LoggerMessage(
        LogLevel.Error,
        "Failed {Count} poisoned workflow(s) that exceeded the reclaim limit with a stale heartbeat"
    )]
    internal static partial void FailedPoisonedWorkflows(this ILogger<DbMaintenanceService> logger, int count);

    [LoggerMessage(
        LogLevel.Warning,
        "Settled poisoned workflow(s) on the step results their workers had saved: {Completed} completed, {Failed} failed on their step's own error"
    )]
    internal static partial void SettledPoisonedWorkflowsOnSavedSteps(
        this ILogger<DbMaintenanceService> logger,
        int completed,
        int failed
    );
}
