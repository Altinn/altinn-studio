using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Data.Context;
using WorkflowEngine.Data.Entities;
using WorkflowEngine.Models;
using WorkflowEngine.Telemetry;
using WorkflowEngine.Telemetry.Extensions;

namespace WorkflowEngine.Data.Repository;

internal sealed partial class EngineRepository
{
    /// <inheritdoc/>
    public async Task<CollectionQueryResult> GetCollections(
        string ns,
        int pageSize,
        string? cursor = null,
        IReadOnlyCollection<string>? keys = null,
        CollectionFailureFilter? failures = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetCollections");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            // The page, its counts and the total are three statements describing one moment, so
            // they read from one snapshot. Under the default READ COMMITTED each takes its own,
            // which lets a collection returned *because* it has a failed workflow come back with
            // that failure already counted away — a row that contradicts the filter that found it.
            // Postgres never raises a serialization failure for a read-only REPEATABLE READ
            // transaction, so this costs a BEGIN/COMMIT and nothing else.
            await using var transaction = await context.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead,
                cancellationToken
            );

            var normalizedNs = WorkflowNamespace.Normalize(ns);

            var baseQuery = context.WorkflowCollections.Where(c => c.Namespace == normalizedNs);

            // Deduplication is the caller's (documented on IEngineRepository.GetCollections): one
            // pass, so the page size it echoes and the unmatched keys reported below agree.
            var requestedKeys = keys is { Count: > 0 } ? keys.ToArray() : null;
            if (requestedKeys is not null)
            {
                baseQuery = baseQuery.Where(c => requestedKeys.Contains(c.Key));
            }
            else if (failures is not null)
            {
                // Discovery is driven workflows → collections: the partial index
                // ix_workflows_namespace_collection_key_failed indexes only the failed rows and
                // carries collection_key and is_head, so the distinct keys resolve without
                // touching the heap; only those collection rows are then fetched. The inverted
                // shape (scan collections with an EXISTS per row) is pathological exactly when
                // failures are rare, which is the normal state. QueryPlanTests pins the index.
                var failedStatuses = PersistentItemStatusMap.Failed;
                var failedWorkflows = context.Workflows.Where(w =>
                    w.Namespace == normalizedNs && w.CollectionKey != null && failedStatuses.Contains(w.Status)
                );

                failedWorkflows = failures switch
                {
                    CollectionFailureFilter.Primary => failedWorkflows.Where(WorkflowRolePredicates.Primary),
                    CollectionFailureFilter.Auxiliary => failedWorkflows.Where(WorkflowRolePredicates.Auxiliary),
                    _ => failedWorkflows,
                };

                var failedKeys = failedWorkflows.Select(w => w.CollectionKey).Distinct();
                baseQuery = baseQuery.Where(c => failedKeys.Contains(c.Key));
            }

            var pageQuery = baseQuery;
            if (cursor is not null)
                pageQuery = pageQuery.Where(c => c.Key.CompareTo(cursor) > 0);

            // Fetch one extra to determine if there's a next page. Ordering (and the cursor
            // comparison above) run under the column's database collation — a stable enumeration
            // order, but not necessarily ordinal; the cursor is opaque to callers.
            var entities = await pageQuery.OrderBy(c => c.Key).Take(pageSize + 1).ToListAsync(cancellationToken);

            string? nextCursor = null;
            if (entities.Count > pageSize)
            {
                entities.RemoveAt(entities.Count - 1);
                nextCursor = entities[^1].Key;
            }

            // The separate COUNT re-runs the filter (for discover mode, the whole semi-join), so
            // skip it whenever the page already proves the total: an annotate page can never
            // overflow by construction, and an untruncated first page is the entire result set.
            int totalCount;
            if (requestedKeys is not null || (cursor is null && nextCursor is null))
                totalCount = entities.Count;
            else
                totalCount = await baseQuery.CountAsync(cancellationToken);

            var counts = await GetCollectionWorkflowCounts(
                context,
                normalizedNs,
                entities.Select(e => e.Key).ToArray(),
                cancellationToken
            );

            var latestFailures = await GetCollectionLatestFailures(
                context,
                normalizedNs,
                entities.Select(e => e.Key).ToArray(),
                cancellationToken
            );

            var collections = entities
                .Select(e => new WorkflowCollectionResponse
                {
                    Key = e.Key,
                    Namespace = e.Namespace,
                    Heads = e.Heads,
                    CreatedAt = e.CreatedAt,
                    UpdatedAt = e.UpdatedAt,
                    // Absent rather than all-zero: a collection row whose workflows are gone
                    // (retention purged them) knows nothing about the instance, and an all-zero
                    // rollup is indistinguishable from "everything settled cleanly" to a caller.
                    // The field is optional precisely so absence can mean "no data".
                    WorkflowCounts = counts.GetValueOrDefault(e.Key),
                    LatestFailure = latestFailures.GetValueOrDefault(e.Key),
                })
                .ToList();

            IReadOnlyList<string>? unmatchedKeys = null;
            if (requestedKeys is not null)
            {
                var matched = collections.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
                unmatchedKeys = requestedKeys.Where(k => !matched.Contains(k)).ToList();
            }

            await transaction.CommitAsync(cancellationToken);

            return new CollectionQueryResult(collections, nextCursor, totalCount, unmatchedKeys);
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

    /// <summary>
    /// Computes the per-collection workflow status rollup for a page of collection keys in a single
    /// grouped query (translated to <c>COUNT(*) FILTER (WHERE …)</c>). Every bucket is split by
    /// <see cref="WorkflowRole"/> (<c>is_head IS DISTINCT FROM false</c> vs <c>is_head = false</c>);
    /// the failed buckets exclude <see cref="PersistentItemStatus.Abandoned"/> — a written-off failure
    /// is not an open one — while the total counts every workflow in the collection.
    /// </summary>
    private static async Task<Dictionary<string, CollectionWorkflowCounts>> GetCollectionWorkflowCounts(
        Context.EngineDbContext context,
        string normalizedNs,
        string[] collectionKeys,
        CancellationToken cancellationToken
    )
    {
        if (collectionKeys.Length == 0)
            return [];

        var activeStatuses = PersistentItemStatusMap.Incomplete;
        var failedStatuses = PersistentItemStatusMap.Failed;

        // The role conditions restate the canonical WorkflowRolePredicates inline (grouped-aggregate
        // lambdas cannot compose an Expression): Primary is IsHead != false, Auxiliary is
        // IsHead == false. Keep them in lockstep with that class; the rollup integration test pins a
        // null directive to the primary bucket.
        var counts = await context
            .Workflows.Where(w =>
                w.Namespace == normalizedNs && w.CollectionKey != null && collectionKeys.Contains(w.CollectionKey)
            )
            .GroupBy(w => w.CollectionKey)
            .Select(g => new
            {
                g.Key,
                Total = g.Count(),
                PrimaryActive = g.Count(w => activeStatuses.Contains(w.Status) && w.IsHead != false),
                PrimaryFailed = g.Count(w => failedStatuses.Contains(w.Status) && w.IsHead != false),
                PrimaryRequeued = g.Count(w => w.Status == PersistentItemStatus.Requeued && w.IsHead != false),
                PrimaryWaiting = g.Count(w => w.Status == PersistentItemStatus.Waiting && w.IsHead != false),
                PrimaryHeld = g.Count(w => w.Status == PersistentItemStatus.Held && w.IsHead != false),
                AuxiliaryActive = g.Count(w => activeStatuses.Contains(w.Status) && w.IsHead == false),
                AuxiliaryFailed = g.Count(w => failedStatuses.Contains(w.Status) && w.IsHead == false),
                AuxiliaryRequeued = g.Count(w => w.Status == PersistentItemStatus.Requeued && w.IsHead == false),
                AuxiliaryWaiting = g.Count(w => w.Status == PersistentItemStatus.Waiting && w.IsHead == false),
                AuxiliaryHeld = g.Count(w => w.Status == PersistentItemStatus.Held && w.IsHead == false),
            })
            .ToListAsync(cancellationToken);

        // The group key is non-null by construction: the query filters CollectionKey != null.
        var result = new Dictionary<string, CollectionWorkflowCounts>(counts.Count, StringComparer.Ordinal);
        foreach (var c in counts)
        {
            if (c.Key is not { } key)
                continue;

            result[key] = new CollectionWorkflowCounts
            {
                Total = c.Total,
                Primary = new WorkflowRoleCounts
                {
                    Active = c.PrimaryActive,
                    Failed = c.PrimaryFailed,
                    Requeued = c.PrimaryRequeued,
                    Waiting = c.PrimaryWaiting,
                    Held = c.PrimaryHeld,
                },
                Auxiliary = new WorkflowRoleCounts
                {
                    Active = c.AuxiliaryActive,
                    Failed = c.AuxiliaryFailed,
                    Requeued = c.AuxiliaryRequeued,
                    Waiting = c.AuxiliaryWaiting,
                    Held = c.AuxiliaryHeld,
                },
            };
        }

        return result;
    }

    // The failed step and its last error are read as GroupFailuresSql reads them, so a collection's latest failure
    // falls in the failure group that counts it. The partial index on failed workflows carries the namespace and
    // the collection key, so only the page's failed rows are visited.
    private const string CollectionLatestFailuresSql = $"""
        SELECT DISTINCT ON (w.collection_key)
               w.collection_key,
               w.id,
               w.updated_at,
               s.operation_id,
               {StepLabelsSql}::text,
               (s.error_history -> -1 ->> 'httpStatusCode')::int,
               s.error_history -> -1 ->> 'errorType',
               left(s.error_history -> -1 ->> 'message', @sample_length)
        FROM engine.workflows w
        JOIN engine.steps s
          ON s.job_id = w.id AND s.status = {PersistentItemStatusMap.FailedSqlLiteral}
        WHERE w.namespace = @ns
          AND w.collection_key = ANY(@keys)
          AND w.status = {PersistentItemStatusMap.FailedSqlLiteral}
        ORDER BY w.collection_key, w.updated_at DESC, w.id
        """;

    /// <summary>
    /// Reads the newest failed workflow of each collection in a page, with the step it stopped on and that
    /// step's last error. Runs on the context's connection, inside the caller's transaction, so it describes the
    /// same moment as the page and its counts.
    /// </summary>
    private static async Task<Dictionary<string, CollectionLatestFailure>> GetCollectionLatestFailures(
        Context.EngineDbContext context,
        string normalizedNs,
        string[] collectionKeys,
        CancellationToken cancellationToken
    )
    {
        if (collectionKeys.Length == 0)
            return [];

        var conn = (NpgsqlConnection)context.Database.GetDbConnection();
        await using var cmd = new NpgsqlCommand(CollectionLatestFailuresSql, conn);
        cmd.Parameters.Add(new NpgsqlParameter<string>("ns", normalizedNs));
        cmd.Parameters.Add(new NpgsqlParameter<string[]>("keys", collectionKeys));
        cmd.Parameters.Add(new NpgsqlParameter<int>("sample_length", SampleMessageLength));

        var result = new Dictionary<string, CollectionLatestFailure>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = new CollectionLatestFailure
            {
                WorkflowId = reader.GetGuid(1),
                FailedAt = await reader.GetFieldValueAsync<DateTimeOffset>(2, cancellationToken),
                StepOperationId = reader.GetString(3),
                StepLabels =
                    JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(4), JsonOptions.Default)
                    ?? [],
                HttpStatusCode = await reader.IsDBNullAsync(5, cancellationToken) ? null : reader.GetInt32(5),
                ErrorType = await reader.IsDBNullAsync(6, cancellationToken) ? null : reader.GetString(6),
                Message = await reader.IsDBNullAsync(7, cancellationToken) ? null : reader.GetString(7),
            };
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<WorkflowCollectionDetailResponse?> GetCollection(
        string key,
        string ns,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetCollection");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var normalizedNs = WorkflowNamespace.Normalize(ns);

            // One database snapshot for the heads and their statuses, for the reason GetCollectionDetails gives
            await using var transaction = await context.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead,
                cancellationToken
            );

            var entity = await context.WorkflowCollections.FirstOrDefaultAsync(
                c => c.Key == key && c.Namespace == normalizedNs,
                cancellationToken
            );

            if (entity is null)
                return null;

            var heads = await GetHeadStatuses(context, entity.Heads, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ToDetailResponse(entity, heads, timeProvider.GetUtcNow());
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
    public async Task<IReadOnlyDictionary<CollectionId, WorkflowCollectionDetailResponse>> GetCollectionDetails(
        IReadOnlyCollection<CollectionId> collections,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity(
            "EngineRepository.GetCollectionDetails",
            tags: [(TelemetryAttributes.BatchSize, collections.Count)]
        );
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            // The heads and their statuses are two statements. Under READ COMMITTED a head could be replaced by a
            // continuation and complete between them, which would show the collection settled while it still runs.
            await using var transaction = await context.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead,
                cancellationToken
            );

            var (keys, namespaces) = collections.Select(c => (c.Key, c.Namespace)).Distinct().ToArray().Unzip();
            var entities = await context
                .WorkflowCollections.FromSql(
                    $"""
                    SELECT wc.*
                    FROM unnest({keys}, {namespaces})
                        AS t(key, namespace)
                    JOIN engine.workflow_collections wc USING (key, namespace)
                    """
                )
                .AsNoTracking()
                .ToListAsync(cancellationToken);

            var heads = await GetHeadStatuses(context, [.. entities.SelectMany(e => e.Heads)], cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            var now = timeProvider.GetUtcNow();
            return entities.ToDictionary(
                e => new CollectionId(e.Namespace, e.Key),
                e => ToDetailResponse(e, heads, now)
            );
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

    /// <summary>
    /// The step counts are correlated subqueries (cheap for a head set) giving consumers a progress indication
    /// without a per-workflow lookup.
    /// </summary>
    private static async Task<Dictionary<Guid, CollectionHeadStatus>> GetHeadStatuses(
        EngineDbContext context,
        Guid[] headIds,
        CancellationToken cancellationToken
    ) =>
        headIds.Length > 0
            ? await context
                .Workflows.Where(w => headIds.Contains(w.Id))
                .Select(w => new CollectionHeadStatus
                {
                    DatabaseId = w.Id,
                    Status = w.Status,
                    Labels = w.Labels,
                    StepsCompleted = w.Steps.Count(s => s.Status == PersistentItemStatus.Completed),
                    StepsTotal = w.Steps.Count,
                    CreatedAt = w.CreatedAt,
                    ResumedAt = w.ResumedAt,
                    WaitingReason =
                        w.Status == PersistentItemStatus.Waiting
                            ? w
                                .Steps.Where(s => s.Status == PersistentItemStatus.Waiting)
                                .OrderBy(s => s.ProcessingOrder)
                                .Select(s => s.LastDeferReason)
                                .FirstOrDefault()
                            : null,
                    FailedAttempts =
                        w.Steps.Where(s => s.Status != PersistentItemStatus.Completed)
                            .OrderBy(s => s.ProcessingOrder)
                            .Select(s => (int?)s.RequeueCount)
                            .FirstOrDefault()
                        ?? 0,
                    FirstFailedAt = w
                        .Steps.Where(s => s.Status != PersistentItemStatus.Completed)
                        .OrderBy(s => s.ProcessingOrder)
                        .Select(s => s.FirstFailedAt)
                        .FirstOrDefault(),
                })
                .ToDictionaryAsync(h => h.DatabaseId, cancellationToken)
            : [];

    private static WorkflowCollectionDetailResponse ToDetailResponse(
        WorkflowCollectionEntity entity,
        Dictionary<Guid, CollectionHeadStatus> heads,
        DateTimeOffset now
    ) =>
        new()
        {
            Key = entity.Key,
            Namespace = entity.Namespace,
            Heads = [.. entity.Heads.Where(heads.ContainsKey).Select(id => heads[id])],
            CurrentTime = now,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
        };

    /// <inheritdoc/>
    public async Task<CursorPaginatedResult> GetActiveWorkflows(
        int pageSize,
        Guid? cursor = null,
        bool includeTotalCount = false,
        string? collectionKey = null,
        string? ns = null,
        IReadOnlyDictionary<string, string>? labelFilters = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetActiveWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.FetchingWorkflows("active");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var baseQuery = context.GetActiveWorkflows(
                collectionKeyFilter: collectionKey,
                namespaceFilter: ns,
                labelFilter: labelFilters
            );

            int? totalCount = includeTotalCount ? await baseQuery.CountAsync(cancellationToken) : null;

            if (totalCount == 0)
            {
                logger.SuccessfullyFetchedWorkflows(0);
                return new CursorPaginatedResult([], null, totalCount);
            }

            IQueryable<Entities.WorkflowEntity> query = baseQuery.OrderBy(wf => wf.Id);

            if (cursor.HasValue)
                query = query.Where(wf => wf.Id > cursor.Value);

            // Fetch one extra to determine if there's a next page
            var workflows = await query.Take(pageSize + 1).ToDomainModel().ToListAsync(cancellationToken);

            Guid? nextCursor = null;
            if (workflows.Count > pageSize)
            {
                workflows.RemoveAt(workflows.Count - 1);
                nextCursor = workflows[^1].DatabaseId;
            }

            logger.SuccessfullyFetchedWorkflows(workflows.Count);

            return new CursorPaginatedResult(workflows, nextCursor, totalCount);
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
    public async Task<CursorPaginatedResult> GetScheduledWorkflows(
        int pageSize,
        Guid? cursor = null,
        string? ns = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetScheduledWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.FetchingWorkflows("scheduled");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            IQueryable<Entities.WorkflowEntity> query = context
                .GetScheduledWorkflows(namespaceFilter: ns)
                .OrderBy(wf => wf.Id);

            if (cursor.HasValue)
                query = query.Where(wf => wf.Id > cursor.Value);

            var workflows = await query.Take(pageSize + 1).ToDomainModel().ToListAsync(cancellationToken);

            Guid? nextCursor = null;
            if (workflows.Count > pageSize)
            {
                workflows.RemoveAt(workflows.Count - 1);
                nextCursor = workflows[^1].DatabaseId;
            }

            logger.SuccessfullyFetchedWorkflows(workflows.Count);

            return new CursorPaginatedResult(workflows, nextCursor);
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
    public async Task<IReadOnlyList<string>> GetDistinctLabelValues(
        string labelKey,
        string? ns = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetDistinctLabelValues");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.FetchingWorkflows("label values");

            await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);

            // Extract distinct values for the given label key from JSONB
            var sql = ns is null
                ? """
                    SELECT DISTINCT labels->>@key AS val
                    FROM engine.workflows
                    WHERE labels IS NOT NULL AND labels ? @key
                    ORDER BY val
                    """
                : """
                    SELECT DISTINCT labels->>@key AS val
                    FROM engine.workflows
                    WHERE labels IS NOT NULL AND labels ? @key
                      AND namespace = @ns
                    ORDER BY val
                    """;

            var results = new List<string>();
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.Add(new NpgsqlParameter<string>("key", labelKey));
            if (ns is not null)
                cmd.Parameters.Add(new NpgsqlParameter<string>("ns", ns));

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!await reader.IsDBNullAsync(0, cancellationToken))
                    results.Add(reader.GetString(0));
            }

            logger.SuccessfullyFetchedWorkflows(results.Count);

            return results;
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
    public async Task<IReadOnlyList<string>> GetDistinctNamespaces(CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetDistinctNamespaces");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.FetchingWorkflows("namespaces");

            await using var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await dbContext
                .Workflows.Select(w => w.Namespace)
                .Distinct()
                .OrderBy(n => n)
                .ToListAsync(cancellationToken);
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
    public async Task<CursorPaginatedResult> QueryWorkflows(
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
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.QueryWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.FetchingWorkflows("query");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var baseQuery = context.GetWorkflowsByStatus(
                statuses,
                search,
                since,
                retriedOnly,
                collectionKeyFilter: collectionKey,
                namespaceFilter: namespaceFilter,
                labelFilter: labelFilters,
                roleFilter: role
            );

            int? totalCount = includeTotalCount ? await baseQuery.CountAsync(cancellationToken) : null;

            if (totalCount == 0)
            {
                logger.SuccessfullyFetchedWorkflows(0);
                return new CursorPaginatedResult([], null, totalCount);
            }

            IQueryable<Entities.WorkflowEntity> query = baseQuery.OrderByDescending(wf => wf.Id);

            if (cursor.HasValue)
                query = query.Where(wf => wf.Id < cursor.Value);

            var workflows = await query.Take(pageSize + 1).ToDomainModel().ToListAsync(cancellationToken);

            Guid? nextCursor = null;
            if (workflows.Count > pageSize)
            {
                workflows.RemoveAt(workflows.Count - 1);
                nextCursor = workflows[^1].DatabaseId;
            }

            logger.SuccessfullyFetchedWorkflows(workflows.Count);

            return new CursorPaginatedResult(workflows, nextCursor, totalCount);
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
    public async Task<int> CountActiveWorkflows(CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.CountActiveWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.CountingWorkflows("active");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var result = await context.GetActiveWorkflows().CountAsync(cancellationToken);

            logger.SuccessfullyFetchedWorkflows(result);

            return result;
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
    public async Task<int> CountRunnableWorkflows(CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.CountRunnableWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.CountingWorkflows("runnable");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var result = await context
                .GetRunnableWorkflows(applyThrottleGate: settings.Value.Throttling.Enabled)
                .CountAsync(cancellationToken);

            logger.SuccessfullyFetchedWorkflows(result);

            return result;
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
    public async Task<int> CountScheduledWorkflows(CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.CountScheduledWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.CountingWorkflows("scheduled");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var result = await context.GetScheduledWorkflows().CountAsync(cancellationToken);

            logger.SuccessfullyFetchedWorkflows(result);

            return result;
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
    public async Task<int> CountFailedWorkflows(CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.CountFailedWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.CountingWorkflows("failed");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var result = await context.GetFailedWorkflows().CountAsync(cancellationToken);

            logger.SuccessfullyFetchedWorkflows(result);

            return result;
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
    public async Task<int> CountSuccessfulWorkflows(CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.CountSuccessfulWorkflows");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.CountingWorkflows("successful");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var result = await context.GetSuccessfulWorkflows().CountAsync(cancellationToken);

            logger.SuccessfullyFetchedWorkflows(result);

            return result;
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
    public async Task<WorkflowStatusCounts> CountWorkflowsByStatus(CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.CountWorkflowsByStatus");
        activity?.DontRecord();
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.CountingWorkflows("all (grouped)");

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);

            var counts = await context
                .Workflows.GroupBy(wf => wf.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);

            var scheduled = await context.Workflows.CountAsync(
                wf => wf.Status == PersistentItemStatus.Enqueued && wf.StartAt > DateTime.UtcNow,
                cancellationToken
            );

            var byStatus = counts.ToDictionary(x => x.Status, x => x.Count);

            logger.SuccessfullyFetchedWorkflows(counts.Sum(x => x.Count));

            return new WorkflowStatusCounts(byStatus, scheduled);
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

    /// <summary>
    /// Each branch reads only the statuses it counts, from <c>ix_workflows_namespace_status_incomplete</c>,
    /// <c>ix_workflows_namespace_status_failed</c> and the enqueued rows, so the statement grows with the incomplete
    /// and failed workflows and never reads the completed and abandoned ones that fill the table.
    /// </summary>
    /// <remarks>
    /// Every status is counted by one branch, the enqueued ones split by whether they start in the future, and the
    /// branches share the statement's snapshot, so a workflow that changes status during the read is counted once.
    /// </remarks>
    internal const string IncompleteAndFailedWorkflowCountsSql = $"""
        SELECT namespace, status, false AS scheduled, COUNT(*)::int
        FROM engine.workflows
        WHERE status IN ({PersistentItemStatusMap.IncompleteSqlList})
          AND status <> {PersistentItemStatusMap.EnqueuedSqlLiteral}
        GROUP BY namespace, status
        UNION ALL
        SELECT namespace, status, false AS scheduled, COUNT(*)::int
        FROM engine.workflows
        WHERE status IN ({PersistentItemStatusMap.FailedSqlList})
        GROUP BY namespace, status
        UNION ALL
        SELECT namespace, {PersistentItemStatusMap.EnqueuedSqlLiteral} AS status,
               COALESCE(start_at > @now, false) AS scheduled, COUNT(*)::int
        FROM engine.workflows
        WHERE status = {PersistentItemStatusMap.EnqueuedSqlLiteral}
        GROUP BY namespace, scheduled
        """;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<NamespaceStatusCount>> CountIncompleteAndFailedWorkflowsByNamespace(
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity(
            "EngineRepository.CountIncompleteAndFailedWorkflowsByNamespace"
        );
        activity?.DontRecord();
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.CountingWorkflows("incomplete and failed, per namespace");

            await using var cmd = dataSource.CreateCommand(IncompleteAndFailedWorkflowCountsSql);
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset>("now", timeProvider.GetUtcNow()));

            var counts = new List<NamespaceStatusCount>();
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
#pragma warning disable CA1849, S6966 // Synchronous GetFieldValue is intentional - data is already buffered after ReadAsync
                counts.Add(
                    new NamespaceStatusCount(
                        reader.GetString(0),
                        (PersistentItemStatus)reader.GetInt32(1),
                        reader.GetBoolean(2),
                        reader.GetInt32(3)
                    )
                );
#pragma warning restore CA1849, S6966
            }

            logger.SuccessfullyFetchedWorkflows(counts.Sum(x => x.Count));

            return counts;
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
    public async Task<PersistentItemStatus?> GetWorkflowStatus(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetWorkflowStatus");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context
                .GetWorkflowById(workflowId, includeSteps: false, includeDependencies: false, includeLinks: false)
                .Where(wf => wf.Namespace == ns)
                .Select(w => new { w.Status })
                .SingleOrDefaultAsync(cancellationToken);

            return entity?.Status;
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
    public async Task<WorkflowStatusInfo?> GetWorkflowStatusInfo(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetWorkflowStatusInfo");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context
                .GetWorkflowById(workflowId, includeSteps: false, includeDependencies: false, includeLinks: false)
                .Where(wf => wf.Namespace == ns)
                .Select(w => new { w.Status, w.UpdatedAt })
                .SingleOrDefaultAsync(cancellationToken);

            return entity is null ? null : new WorkflowStatusInfo(entity.Status, entity.UpdatedAt);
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
    public async Task<WorkflowCancellationInfo?> GetCancellationInfo(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetCancellationInfo");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context
                .GetWorkflowById(workflowId, includeSteps: false, includeDependencies: false, includeLinks: false)
                .Where(wf => wf.Namespace == ns)
                .Select(w => new { w.Status, w.CancellationRequestedAt })
                .SingleOrDefaultAsync(cancellationToken);

            if (entity is null)
                return null;

            return new WorkflowCancellationInfo(entity.Status, entity.CancellationRequestedAt);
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
    public async Task<IReadOnlyList<Guid>> GetPendingCancellations(
        IReadOnlyList<Guid> inFlightIds,
        CancellationToken cancellationToken
    )
    {
        if (inFlightIds.Count == 0)
            return [];

        using var activity = Metrics.Source.StartActivity("EngineRepository.GetPendingCancellations");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            var ids = inFlightIds as Guid[] ?? [.. inFlightIds];
            List<Guid> result = [];

            await ExecuteWithRetry(
                async ct =>
                {
                    await using var conn = await dataSource.OpenConnectionAsync(ct);
                    const string sql = """
                        SELECT id FROM engine.workflows
                        WHERE id = ANY(@ids) AND cancellation_requested_at IS NOT NULL
                        """;

                    await using var cmd = new NpgsqlCommand(sql, conn);
                    cmd.Parameters.Add(new NpgsqlParameter<Guid[]>("ids", ids));

                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        result.Add(reader.GetGuid(0));
                    }
                },
                cancellationToken
            );

            return result;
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
    public async Task<Workflow?> GetWorkflow(Guid workflowId, string ns, CancellationToken cancellationToken = default)
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetWorkflow");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.FetchingWorkflowById(workflowId);

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context
                .GetWorkflowById(workflowId)
                .Where(wf => wf.Namespace == ns)
                .SingleOrDefaultAsync(cancellationToken);

            if (entity is null)
            {
                logger.WorkflowNotFound(workflowId);
                return null;
            }

            return entity.ToDomainModel();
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
    public async Task<IReadOnlyList<Workflow>?> GetWorkflowDependencyGraph(
        Guid workflowId,
        string ns,
        int? limit = null,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity("EngineRepository.GetWorkflowDependencyGraph");
        using var slot = await limiter.AcquireDbSlot(activity?.Context, cancellationToken);

        try
        {
            logger.FetchingWorkflowById(workflowId);

            List<Guid> graphWorkflowIds = [];
            await ExecuteWithRetry(
                async ct =>
                {
                    await using var conn = await dataSource.OpenConnectionAsync(ct);
                    graphWorkflowIds = await GetWorkflowDependencyGraphIds(conn, workflowId, ns, limit, ct);
                },
                cancellationToken
            );

            if (graphWorkflowIds.Count == 0)
            {
                // CTE seed filters by id + namespace, so an empty result means the
                // workflow does not exist in this namespace.
                logger.WorkflowNotFound(workflowId);
                return null;
            }

            await using var context = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context
                .GetWorkflowsByIds(graphWorkflowIds, namespaceFilter: ns)
                .AsNoTracking()
                .OrderBy(wf => wf.CreatedAt)
                .ThenBy(wf => wf.OperationId)
                .ThenBy(wf => wf.Id)
                .ToDomainModel()
                .ToListAsync(cancellationToken);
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

    /// <summary>
    /// Returns workflow IDs in the connected component reachable from the root workflow
    /// through dependency and link relations in either direction, scoped to the namespace.
    /// When <paramref name="limit"/> is set, keeps only the most recently created workflows,
    /// bounding the hydration cost for pathologically large components.
    /// </summary>
    private static async Task<List<Guid>> GetWorkflowDependencyGraphIds(
        NpgsqlConnection conn,
        Guid workflowId,
        string ns,
        int? limit,
        CancellationToken cancellationToken
    )
    {
        // Postgres only permits a single recursive UNION; flatten both relations and both
        // directions into one neighbor subquery rather than four parallel recursive arms.
        const string sql = """
            WITH RECURSIVE graph AS (
                SELECT w.id
                FROM engine.workflows w
                WHERE w.id = @id
                  AND w.namespace = @ns
                UNION
                SELECT n.neighbor_id
                FROM (
                    SELECT wd.workflow_id AS neighbor_id, wd.depends_on_workflow_id AS from_id
                    FROM engine.workflow_dependency wd
                    UNION ALL
                    SELECT wd.depends_on_workflow_id AS neighbor_id, wd.workflow_id AS from_id
                    FROM engine.workflow_dependency wd
                    UNION ALL
                    SELECT wl.linked_workflow_id AS neighbor_id, wl.workflow_id AS from_id
                    FROM engine.workflow_link wl
                    UNION ALL
                    SELECT wl.workflow_id AS neighbor_id, wl.linked_workflow_id AS from_id
                    FROM engine.workflow_link wl
                ) n
                JOIN engine.workflows w ON w.id = n.neighbor_id
                JOIN graph g ON n.from_id = g.id
                WHERE w.namespace = @ns
            )
            SELECT g.id
            FROM graph g
            JOIN engine.workflows w ON w.id = g.id
            ORDER BY w.created_at DESC, w.id DESC
            LIMIT @limit
            """;

        var workflowIds = new List<Guid>();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add(new NpgsqlParameter<Guid>("id", workflowId));
        cmd.Parameters.Add(new NpgsqlParameter<string>("ns", ns));
        cmd.Parameters.Add(new NpgsqlParameter<int?>("limit", limit) { NpgsqlDbType = NpgsqlDbType.Integer });

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            workflowIds.Add(reader.GetGuid(0));
        }

        return workflowIds;
    }
}
