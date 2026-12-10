using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Models;
using WorkflowEngine.Models.Exceptions;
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

    /// <summary>
    /// How much of an error message is read when it is normalized. The rest is not looked at.
    /// </summary>
    private const int NormalizedSourceLength = 2000;

    // The parts of a message that differ between two failures with the same cause: UUIDs, W3C trace ids,
    // timestamps, hex strings of 16 characters or more, and numbers of four digits or more. Shorter numbers stay,
    // so an HTTP status in the text still tells two causes apart. Where two alternatives match at the same place
    // PostgreSQL takes the longest, so a UUID is one match and not five.
    private const string VolatileTextPattern =
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"
        + "|[0-9a-f]{2}-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}"
        + "|[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}:[0-9]{2}([.][0-9]+)?(Z|[+-][0-9]{2}:?[0-9]{2})?"
        + "|[0-9a-fA-F]{16,}"
        + "|[0-9]{4,}";

    // The last error's message with those parts replaced by an asterisk. The list and the selection both use this
    // expression, so a variant the list counts is exactly what its normalized message selects. A step without a
    // message reads as the empty text.
    private const string NormalizedMessageSql = $"""
        left(
            regexp_replace(
                left(COALESCE(s.error_history -> -1 ->> 'message', ''), @normalized_source_length),
                '{VolatileTextPattern}',
                '*',
                'g'
            ),
            @normalized_length
        )
        """;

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
    //
    // One row per message variant of a group, largest group and largest variant first. Every row repeats its
    // group's totals, which count all of the group's variants, also those past @max_variants.
    private const string GroupFailuresSql = $"""
        SELECT group_position, step_operation_id, step_labels::text, http_status_code, error_type, count,
               first_failed_at, last_failed_at, sample_message, sample_workflow_id, sample_collection_key,
               variant_total, normalized_message, variant_count, variant_first_failed_at, variant_last_failed_at,
               variant_sample_workflow_id, variant_sample_collection_key
        FROM (
            SELECT v.*,
                   dense_rank() OVER (
                       ORDER BY v.count DESC, v.last_failed_at DESC, v.step_operation_id, v.step_labels,
                                v.http_status_code, v.error_type
                   ) AS group_position,
                   count(*) OVER same_cause AS variant_total,
                   row_number() OVER (
                       same_cause
                       ORDER BY v.variant_count DESC, v.variant_last_failed_at DESC, v.normalized_message
                   ) AS variant_position
            FROM (
                SELECT DISTINCT ON (
                           f.step_operation_id, f.step_labels, f.http_status_code, f.error_type,
                           f.normalized_message
                       )
                       f.step_operation_id,
                       f.step_labels,
                       f.http_status_code,
                       f.error_type,
                       count(*) OVER same_cause AS count,
                       min(f.failed_at) OVER same_cause AS first_failed_at,
                       max(f.failed_at) OVER same_cause AS last_failed_at,
                       first_value(left(f.message, @sample_length)) OVER newest_in_cause AS sample_message,
                       first_value(f.workflow_id) OVER newest_in_cause AS sample_workflow_id,
                       first_value(f.collection_key) OVER newest_in_cause AS sample_collection_key,
                       f.normalized_message,
                       count(*) OVER same_variant AS variant_count,
                       min(f.failed_at) OVER same_variant AS variant_first_failed_at,
                       max(f.failed_at) OVER same_variant AS variant_last_failed_at,
                       f.workflow_id AS variant_sample_workflow_id,
                       f.collection_key AS variant_sample_collection_key
                FROM (
                    SELECT s.operation_id AS step_operation_id,
                           {StepLabelsSql} AS step_labels,
                           (s.error_history -> -1 ->> 'httpStatusCode')::int AS http_status_code,
                           s.error_history -> -1 ->> 'errorType' AS error_type,
                           s.error_history -> -1 ->> 'message' AS message,
                           {NormalizedMessageSql} AS normalized_message,
                           w.id AS workflow_id,
                           w.collection_key,
                           w.updated_at AS failed_at
                    FROM engine.workflows w
                    JOIN engine.steps s
                      ON s.job_id = w.id AND s.status = {PersistentItemStatusMap.FailedSqlLiteral}
                    WHERE w.namespace = @ns
                      AND w.status = {PersistentItemStatusMap.FailedSqlLiteral}
                      AND (@failed_from::timestamptz IS NULL OR w.updated_at >= @failed_from)
                      AND (@failed_before::timestamptz IS NULL OR w.updated_at < @failed_before)
                ) f
                WINDOW same_cause AS (
                           PARTITION BY f.step_operation_id, f.step_labels, f.http_status_code, f.error_type
                       ),
                       newest_in_cause AS (
                           PARTITION BY f.step_operation_id, f.step_labels, f.http_status_code, f.error_type
                           ORDER BY f.failed_at DESC, f.workflow_id
                       ),
                       same_variant AS (
                           PARTITION BY f.step_operation_id, f.step_labels, f.http_status_code, f.error_type,
                                        f.normalized_message
                       )
                ORDER BY f.step_operation_id, f.step_labels, f.http_status_code, f.error_type,
                         f.normalized_message, f.failed_at DESC, f.workflow_id
            ) v
            WINDOW same_cause AS (
                PARTITION BY v.step_operation_id, v.step_labels, v.http_status_code, v.error_type
            )
        ) g
        WHERE group_position <= @max_groups AND variant_position <= @max_variants
        ORDER BY group_position, variant_position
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
              AND (@normalized_message::text IS NULL OR {NormalizedMessageSql} = @normalized_message)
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
        RETURNING w.id, w.backoff_until, n.position, w.namespace, w.collection_key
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
        int maxVariants,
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
                    cmd.Parameters.Add(new NpgsqlParameter<int>("max_variants", maxVariants));
                    AddNormalization(cmd);

                    long? groupPosition = null;
                    List<WorkflowFailureVariant> variants = [];
                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        var position = reader.GetInt64(0);
                        if (position != groupPosition)
                        {
                            groupPosition = position;
                            variants = [];
                            groups.Add(
                                new WorkflowFailureGroup(
                                    StepOperationId: reader.GetString(1),
                                    StepLabels: JsonSerializer.Deserialize<Dictionary<string, string>>(
                                        reader.GetString(2),
                                        JsonOptions.Default
                                    ) ?? [],
                                    HttpStatusCode: await reader.IsDBNullAsync(3, ct) ? null : reader.GetInt32(3),
                                    ErrorType: await reader.IsDBNullAsync(4, ct) ? null : reader.GetString(4),
                                    Count: checked((int)reader.GetInt64(5)),
                                    FirstFailedAt: await reader.GetFieldValueAsync<DateTimeOffset>(6, ct),
                                    LastFailedAt: await reader.GetFieldValueAsync<DateTimeOffset>(7, ct),
                                    SampleMessage: await reader.IsDBNullAsync(8, ct) ? null : reader.GetString(8),
                                    SampleWorkflowId: reader.GetGuid(9),
                                    SampleCollectionKey: await reader.IsDBNullAsync(10, ct)
                                        ? null
                                        : reader.GetString(10),
                                    VariantCount: checked((int)reader.GetInt64(11)),
                                    Variants: variants
                                )
                            );
                        }

                        variants.Add(
                            new WorkflowFailureVariant(
                                NormalizedMessage: reader.GetString(12),
                                Count: checked((int)reader.GetInt64(13)),
                                FirstFailedAt: await reader.GetFieldValueAsync<DateTimeOffset>(14, ct),
                                LastFailedAt: await reader.GetFieldValueAsync<DateTimeOffset>(15, ct),
                                SampleWorkflowId: reader.GetGuid(16),
                                SampleCollectionKey: await reader.IsDBNullAsync(17, ct) ? null : reader.GetString(17)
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
                    List<CollectionId?> collections = [];

                    await using var conn = await dataSource.OpenConnectionAsync(ct);
                    await using var tx = await conn.BeginTransactionAsync(ct);

                    List<(Guid Id, DateTimeOffset ReleaseAt, long Position)> released = [];
                    await using (var cmd = new NpgsqlCommand(ResumeSelectedSql, conn, tx))
                    {
                        AddSelection(cmd, ns, selection);
                        cmd.Parameters.Add(new NpgsqlParameter<int>("limit", limit));
                        cmd.Parameters.Add(Timestamp("now", resumedAt));
                        cmd.Parameters.Add(Timestamp("release_from", releaseFrom));
                        cmd.Parameters.Add(new NpgsqlParameter<TimeSpan>("release_interval", releaseInterval));

                        await using var reader = await cmd.ExecuteReaderAsync(ct);
                        while (await reader.ReadAsync(ct))
                        {
                            released.Add(
                                (
                                    reader.GetGuid(0),
                                    await reader.GetFieldValueAsync<DateTimeOffset>(1, ct),
                                    reader.GetInt64(2)
                                )
                            );
                            collections.Add(await ReadCollectionId(reader, 3, ct));
                        }
                    }

                    if (released.Count > 0)
                    {
                        released.Sort((first, second) => first.Position.CompareTo(second.Position));
                        resumed.AddRange(released.Select(row => row.Id));
                        lastReleaseAt = released[^1].ReleaseAt;

                        Guid[] resumedIds = [.. resumed];
                        foreach (
                            var dependent in await ResumeDependents(
                                conn,
                                tx,
                                resumedIds,
                                resumedAt,
                                runnableFrom: resumedAt,
                                ct
                            )
                        )
                        {
                            cascadeResumed.Add(dependent.Id);
                            collections.Add(dependent.Collection);
                        }
                        await ResetUnfinishedSteps(conn, tx, [.. resumedIds, .. cascadeResumed], resumedAt, ct);
                    }

                    await using (var cmd = new NpgsqlCommand(CountSelectedSql, conn, tx))
                    {
                        AddSelection(cmd, ns, selection);
                        remaining = checked((int)(long)(await cmd.ExecuteScalarAsync(ct) ?? 0L));
                    }

                    if (resumed.Count > 0)
                        await NotifyChanged(conn, tx, collections, ct);

                    await CommitOnce(tx, ct);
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

    /// <summary>
    /// Commits a bulk resume. Each attempt selects its own workflows, so an attempt after a commit that took effect
    /// would resume the next batch on top of the first, past the caller's limit. Only an error the database itself
    /// answers with says the commit did not happen. Any other failure leaves it unknown, and ends the retries.
    /// </summary>
    private static async Task CommitOnce(NpgsqlTransaction tx, CancellationToken cancellationToken)
    {
        try
        {
            await tx.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not PostgresException and not OperationCanceledException)
        {
            throw new CommitOutcomeUnknownException(ex);
        }
    }

    // Npgsql writes a timestamptz only from an instant given in UTC. A caller may give the same instant with
    // another offset.
    private static NpgsqlParameter<DateTimeOffset> Timestamp(string name, DateTimeOffset value) =>
        new(name, value.ToUniversalTime());

    private static void AddSelection(NpgsqlCommand cmd, string ns, WorkflowFailureSelection selection)
    {
        cmd.Parameters.Add(new NpgsqlParameter<string>("ns", ns));
        cmd.Parameters.Add(Timestamp("failed_before", selection.FailedBefore));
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
        cmd.Parameters.Add(NullableText("normalized_message", selection.NormalizedMessage));
        AddNormalization(cmd);
    }

    private static void AddNormalization(NpgsqlCommand cmd)
    {
        cmd.Parameters.Add(new NpgsqlParameter<int>("normalized_source_length", NormalizedSourceLength));
        cmd.Parameters.Add(
            new NpgsqlParameter<int>("normalized_length", ResumeFailedWorkflowsRequest.MaxNormalizedMessageLength)
        );
    }

    private static NpgsqlParameter NullableTimestamp(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value.HasValue ? value.Value.ToUniversalTime() : DBNull.Value };

    private static NpgsqlParameter NullableText(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = value is null ? DBNull.Value : value };

    /// <summary>
    /// Resumes every workflow that transitively depends on one of <paramref name="rootIds"/> and is in
    /// DependencyFailed. Returns the workflows it resumed, each with its collection.
    /// </summary>
    /// <remarks>
    /// A dependent runs when the workflows it depends on have finished, whatever <paramref name="runnableFrom"/>
    /// is. What the value decides is its place in the queue then: with none it goes ahead of every workflow created
    /// after it, and with one it goes behind the workflows that have none, which is all new work.
    /// </remarks>
    private static async Task<List<(Guid Id, CollectionId? Collection)>> ResumeDependents(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid[] rootIds,
        DateTimeOffset resumedAt,
        DateTimeOffset? runnableFrom,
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
                backoff_until = @runnable_from,
                throttled_until = NULL,
                execution_started_at = NULL,
                heartbeat_at = NULL,
                lease_token = NULL,
                reclaim_count = 0,
                resumed_at = @now,
                updated_at = @now
            FROM dependents d
            WHERE w.id = d.id
            RETURNING w.id, w.namespace, w.collection_key
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]>("ids", rootIds));
        cmd.Parameters.Add(new NpgsqlParameter<int>("depFailed", (int)PersistentItemStatus.DependencyFailed));
        cmd.Parameters.Add(new NpgsqlParameter<int>("enqueued", (int)PersistentItemStatus.Enqueued));
        cmd.Parameters.Add(Timestamp("now", resumedAt));
        cmd.Parameters.Add(NullableTimestamp("runnable_from", runnableFrom));

        List<(Guid Id, CollectionId? Collection)> dependents = [];
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            dependents.Add((reader.GetGuid(0), await ReadCollectionId(reader, 1, cancellationToken)));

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
        cmd.Parameters.Add(Timestamp("now", resumedAt));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
