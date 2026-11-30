using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Models;
using WorkflowEngine.Telemetry;
using WorkflowEngine.Telemetry.Extensions;

namespace WorkflowEngine.Data.Repository;

internal sealed partial class EngineRepository
{
    /// <summary>
    /// How much of an error message a failure group carries as its sample.
    /// </summary>
    private const int SampleMessageLength = 2000;

    // A step without labels holds SQL NULL, JSON null or an empty object, depending on how it was written. All
    // three read as an empty object, so they compare equal.
    private const string StepLabelsSql = "COALESCE(NULLIF(s.labels, 'null'::jsonb), '{}'::jsonb)";

    // Only Failed is grouped and selected. Canceled and Abandoned were someone's decision, and DependencyFailed
    // has no failed step of its own: it follows the workflow it depends on through the cascade.
    //
    // The failed step is the one that shares the workflow's status, and its cause is its last error. A step that
    // never wrote back holds JSON null in error_history, and `->` on anything but an array is SQL NULL, so such a
    // step reads as a failure with no status, type or message instead of raising.
    //
    // updated_at is when the workflow failed: nothing writes a Failed row again until it leaves the status.
    //
    // The step's labels are part of the cause. A caller that names its steps by position, as the app runtime does,
    // says in the labels which piece of work the position holds, and two pieces of work are two causes.
    private const string GroupFailuresSql = $"""
        SELECT step_operation_id, step_labels::text, http_status_code, error_type, count, first_failed_at,
               last_failed_at, sample_message, sample_workflow_id, sample_collection_key
        FROM (
            SELECT DISTINCT ON (f.step_operation_id, f.step_labels, f.http_status_code, f.error_type)
                   f.step_operation_id,
                   f.step_labels,
                   f.http_status_code,
                   f.error_type,
                   count(*) OVER same_cause AS count,
                   min(f.failed_at) OVER same_cause AS first_failed_at,
                   max(f.failed_at) OVER same_cause AS last_failed_at,
                   left(f.message, @sample_length) AS sample_message,
                   f.workflow_id AS sample_workflow_id,
                   f.collection_key AS sample_collection_key
            FROM (
                SELECT s.operation_id AS step_operation_id,
                       {StepLabelsSql} AS step_labels,
                       (s.error_history -> -1 ->> 'httpStatusCode')::int AS http_status_code,
                       s.error_history -> -1 ->> 'errorType' AS error_type,
                       s.error_history -> -1 ->> 'message' AS message,
                       w.id AS workflow_id,
                       w.collection_key,
                       w.updated_at AS failed_at
                FROM engine.workflows w
                JOIN engine.steps s ON s.job_id = w.id AND s.status = {PersistentItemStatusMap.FailedSqlLiteral}
                WHERE w.namespace = @ns
                  AND w.status = {PersistentItemStatusMap.FailedSqlLiteral}
                  AND (@failed_from::timestamptz IS NULL OR w.updated_at >= @failed_from)
                  AND (@failed_before::timestamptz IS NULL OR w.updated_at < @failed_before)
            ) f
            WINDOW same_cause AS (
                PARTITION BY f.step_operation_id, f.step_labels, f.http_status_code, f.error_type
            )
            ORDER BY f.step_operation_id, f.step_labels, f.http_status_code, f.error_type,
                     f.failed_at DESC, f.workflow_id
        ) g
        ORDER BY count DESC, last_failed_at DESC, step_operation_id
        LIMIT @max_groups
        """;

    private const string SelectedFailuresPredicate = $"""
        w.namespace = @ns
        AND w.status = {PersistentItemStatusMap.FailedSqlLiteral}
        AND w.updated_at < @failed_before
        AND (@failed_from::timestamptz IS NULL OR w.updated_at >= @failed_from)
        AND EXISTS (
            SELECT 1
            FROM engine.steps s
            WHERE s.job_id = w.id
              AND s.status = {PersistentItemStatusMap.FailedSqlLiteral}
              AND s.operation_id = @step_operation_id
              AND {StepLabelsSql} = @step_labels::jsonb
              AND (s.error_history -> -1 ->> 'httpStatusCode')::int IS NOT DISTINCT FROM @http_status_code::int
              AND (s.error_history -> -1 ->> 'errorType') IS NOT DISTINCT FROM @error_type::text
              AND (
                  @message_contains::text IS NULL
                  OR strpos(s.error_history -> -1 ->> 'message', @message_contains) > 0
              )
        )
        """;

    // Oldest failure first, so the workflows that have waited longest are released first. The lock is taken before
    // the numbering because FOR UPDATE cannot sit in a query with a window function. SKIP LOCKED leaves a row
    // another resume or abandon holds to that caller.
    //
    // A resumed row gets a backoff_until even when it may run at once. The fetch orders by backoff_until NULLS
    // FIRST, then created_at, so a row with NULL and an old created_at would run ahead of every new workflow in
    // the engine. With a value it queues behind them.
    private const string ResumeSelectedSql = $"""
        WITH locked AS (
            SELECT w.id, w.updated_at
            FROM engine.workflows w
            WHERE {SelectedFailuresPredicate}
            ORDER BY w.updated_at, w.id
            LIMIT @limit
            FOR UPDATE OF w SKIP LOCKED
        ),
        numbered AS (
            SELECT id, row_number() OVER (ORDER BY updated_at, id) AS position FROM locked
        )
        UPDATE engine.workflows w
        SET status = {PersistentItemStatusMap.EnqueuedSqlLiteral},
            cancellation_requested_at = NULL,
            backoff_until = @release_from + (n.position - 1) * @release_interval,
            throttled_until = NULL,
            execution_started_at = NULL,
            heartbeat_at = NULL,
            lease_token = NULL,
            reclaim_count = 0,
            resumed_at = @now,
            updated_at = @now
        FROM numbered n
        WHERE w.id = n.id
        RETURNING w.id, w.backoff_until, n.position
        """;

    private const string CountSelectedSql = $"""
        SELECT count(*) FROM engine.workflows w WHERE {SelectedFailuresPredicate}
        """;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<WorkflowFailureGroup>> GetFailureGroups(
        string ns,
        DateTimeOffset? failedFrom,
        DateTimeOffset? failedBefore,
        int maxGroups,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetFailureGroups");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            List<WorkflowFailureGroup> groups = [];
            await ExecuteWithRetry(
                async ct =>
                {
                    groups.Clear();

                    await using var conn = await dataSource.OpenConnectionAsync(ct);
                    await using var cmd = new NpgsqlCommand(GroupFailuresSql, conn);
                    cmd.Parameters.Add(new NpgsqlParameter<string>("ns", ns));
                    cmd.Parameters.Add(NullableTimestamp("failed_from", failedFrom));
                    cmd.Parameters.Add(NullableTimestamp("failed_before", failedBefore));
                    cmd.Parameters.Add(new NpgsqlParameter<int>("sample_length", SampleMessageLength));
                    cmd.Parameters.Add(new NpgsqlParameter<int>("max_groups", maxGroups));

                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        groups.Add(
                            new WorkflowFailureGroup(
                                StepOperationId: reader.GetString(0),
                                StepLabels: JsonSerializer.Deserialize<Dictionary<string, string>>(
                                    reader.GetString(1),
                                    JsonOptions.Default
                                ) ?? [],
                                HttpStatusCode: await reader.IsDBNullAsync(2, ct) ? null : reader.GetInt32(2),
                                ErrorType: await reader.IsDBNullAsync(3, ct) ? null : reader.GetString(3),
                                Count: checked((int)reader.GetInt64(4)),
                                FirstFailedAt: await reader.GetFieldValueAsync<DateTimeOffset>(5, ct),
                                LastFailedAt: await reader.GetFieldValueAsync<DateTimeOffset>(6, ct),
                                SampleMessage: await reader.IsDBNullAsync(7, ct) ? null : reader.GetString(7),
                                SampleWorkflowId: reader.GetGuid(8),
                                SampleCollectionKey: await reader.IsDBNullAsync(9, ct) ? null : reader.GetString(9)
                            )
                        );
                    }
                },
                cancellationToken
            );

            return groups;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            activity?.Errored(ex);
            logger.FailedToFetchWorkflows(ex.Message, ex);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<BulkResumeResult> ResumeFailedWorkflows(
        string ns,
        WorkflowFailureSelection selection,
        int limit,
        DateTimeOffset resumedAt,
        DateTimeOffset releaseFrom,
        TimeSpan releaseInterval,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.ResumeFailedWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            List<Guid> resumed = [];
            List<Guid> cascadeResumed = [];
            DateTimeOffset? lastReleaseAt = null;
            var remaining = 0;

            await ExecuteWithRetry(
                async ct =>
                {
                    resumed.Clear();
                    cascadeResumed.Clear();
                    lastReleaseAt = null;

                    await using var conn = await dataSource.OpenConnectionAsync(ct);
                    await using var tx = await conn.BeginTransactionAsync(ct);

                    List<(Guid Id, DateTimeOffset ReleaseAt, long Position)> released = [];
                    await using (var cmd = new NpgsqlCommand(ResumeSelectedSql, conn, tx))
                    {
                        AddSelection(cmd, ns, selection);
                        cmd.Parameters.Add(new NpgsqlParameter<int>("limit", limit));
                        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("now", resumedAt));
                        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("release_from", releaseFrom));
                        cmd.Parameters.Add(new NpgsqlParameter<TimeSpan>("release_interval", releaseInterval));

                        await using var reader = await cmd.ExecuteReaderAsync(ct);
                        while (await reader.ReadAsync(ct))
                            released.Add(
                                (
                                    reader.GetGuid(0),
                                    await reader.GetFieldValueAsync<DateTimeOffset>(1, ct),
                                    reader.GetInt64(2)
                                )
                            );
                    }

                    if (released.Count > 0)
                    {
                        released.Sort((first, second) => first.Position.CompareTo(second.Position));
                        resumed.AddRange(released.Select(row => row.Id));
                        lastReleaseAt = released[^1].ReleaseAt;

                        Guid[] resumedIds = [.. resumed];
                        cascadeResumed.AddRange(await ResumeDependents(conn, tx, resumedIds, resumedAt, ct));
                        await ResetUnfinishedSteps(conn, tx, [.. resumedIds, .. cascadeResumed], resumedAt, ct);
                    }

                    await using (var cmd = new NpgsqlCommand(CountSelectedSql, conn, tx))
                    {
                        AddSelection(cmd, ns, selection);
                        remaining = checked((int)(long)(await cmd.ExecuteScalarAsync(ct) ?? 0L));
                    }

                    await tx.CommitAsync(ct);

                    if (resumed.Count > 0)
                    {
                        await using var notifyCmd = new NpgsqlCommand("NOTIFY status_changed", conn);
                        await notifyCmd.ExecuteNonQueryAsync(ct);
                    }
                },
                cancellationToken
            );

            return new BulkResumeResult(resumed, cascadeResumed, lastReleaseAt, remaining);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            activity?.Errored(ex);
            logger.FailedToBulkResumeWorkflows(ns, ex.Message, ex);
            throw;
        }
    }

    private static void AddSelection(NpgsqlCommand cmd, string ns, WorkflowFailureSelection selection)
    {
        cmd.Parameters.Add(new NpgsqlParameter<string>("ns", ns));
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("failed_before", selection.FailedBefore));
        cmd.Parameters.Add(NullableTimestamp("failed_from", selection.FailedFrom));
        cmd.Parameters.Add(new NpgsqlParameter<string>("step_operation_id", selection.StepOperationId));
        cmd.Parameters.Add(
            new NpgsqlParameter<string>(
                "step_labels",
                JsonSerializer.Serialize(selection.StepLabels, JsonOptions.Default)
            )
        );
        cmd.Parameters.Add(
            new NpgsqlParameter("http_status_code", NpgsqlDbType.Integer)
            {
                Value = selection.HttpStatusCode.HasValue ? selection.HttpStatusCode.Value : DBNull.Value,
            }
        );
        cmd.Parameters.Add(NullableText("error_type", selection.ErrorType));
        cmd.Parameters.Add(NullableText("message_contains", selection.MessageContains));
    }

    private static NpgsqlParameter NullableTimestamp(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value.HasValue ? value.Value.ToUniversalTime() : DBNull.Value };

    private static NpgsqlParameter NullableText(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = value is null ? DBNull.Value : value };

    /// <summary>
    /// Resumes every workflow that transitively depends on one of <paramref name="rootIds"/> and is in
    /// DependencyFailed. Returns the workflows it resumed.
    /// </summary>
    private static async Task<List<Guid>> ResumeDependents(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid[] rootIds,
        DateTimeOffset resumedAt,
        CancellationToken cancellationToken
    )
    {
        const string sql = """
            WITH RECURSIVE dependents AS (
                SELECT wd.workflow_id AS id
                FROM engine.workflow_dependency wd
                JOIN engine.workflows w ON w.id = wd.workflow_id
                WHERE wd.depends_on_workflow_id = ANY(@ids)
                  AND w.status = @depFailed
                UNION
                SELECT wd.workflow_id
                FROM engine.workflow_dependency wd
                JOIN engine.workflows w ON w.id = wd.workflow_id
                JOIN dependents d ON wd.depends_on_workflow_id = d.id
                WHERE w.status = @depFailed
            )
            UPDATE engine.workflows w
            SET status = @enqueued,
                cancellation_requested_at = NULL,
                backoff_until = NULL,
                throttled_until = NULL,
                execution_started_at = NULL,
                heartbeat_at = NULL,
                lease_token = NULL,
                reclaim_count = 0,
                resumed_at = @now,
                updated_at = @now
            FROM dependents d
            WHERE w.id = d.id
            RETURNING w.id
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]>("ids", rootIds));
        cmd.Parameters.Add(new NpgsqlParameter<int>("depFailed", (int)PersistentItemStatus.DependencyFailed));
        cmd.Parameters.Add(new NpgsqlParameter<int>("enqueued", (int)PersistentItemStatus.Enqueued));
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("now", resumedAt));

        List<Guid> dependents = [];
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            dependents.Add(reader.GetGuid(0));

        return dependents;
    }

    /// <summary>
    /// Puts every step of the resumed workflows that has not completed back to Enqueued, with its retry and
    /// deferral counters cleared. The error history stays.
    /// </summary>
    private static async Task ResetUnfinishedSteps(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid[] workflowIds,
        DateTimeOffset resumedAt,
        CancellationToken cancellationToken
    )
    {
        const string sql = """
            UPDATE engine.steps
            SET status = @enqueued,
                requeue_count = 0,
                first_failed_at = NULL,
                defer_count = 0,
                first_deferred_at = NULL,
                last_deferred_at = NULL,
                last_defer_reason = NULL,
                execution_started_at = NULL,
                updated_at = @now
            WHERE job_id = ANY(@ids)
              AND status != @completed
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]>("ids", workflowIds));
        cmd.Parameters.Add(new NpgsqlParameter<int>("enqueued", (int)PersistentItemStatus.Enqueued));
        cmd.Parameters.Add(new NpgsqlParameter<int>("completed", (int)PersistentItemStatus.Completed));
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("now", resumedAt));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
