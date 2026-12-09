using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;
using Altinn.Studio.Designer.Repository.ORMImplementation.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Altinn.Studio.Designer.Repository.ORMImplementation;

/// <summary>
/// Stores the nightly counts of published apps in designer.published_apps_counts.
/// </summary>
public sealed class PublishedAppsRepository : IPublishedAppsRepository
{
    // The first count in an environment has nothing to compare with, so it adds nothing. Otherwise the whole
    // starting stock would look like apps published that day. A service owner that is counted for the first
    // time later has published its first apps there, and they are all new.
    private const string UpsertSql = """
        WITH previous AS (
            SELECT apps
            FROM designer.published_apps_counts
            WHERE org = @org
                AND environment = @environment
                AND counted_on < @counted_on
            ORDER BY counted_on DESC
            LIMIT 1
        ),
        changes AS (
            SELECT
                (SELECT count(*) FROM unnest(@apps) AS app
                    WHERE app <> ALL (previous.apps)) AS added_count,
                (SELECT count(*) FROM unnest(previous.apps) AS app
                    WHERE app <> ALL (@apps)) AS removed_count
            FROM previous
        )
        INSERT INTO designer.published_apps_counts (
            org,
            environment,
            counted_on,
            counted_at,
            app_count,
            added_count,
            removed_count,
            apps
        )
        VALUES (
            @org,
            @environment,
            @counted_on,
            @counted_at,
            cardinality(@apps),
            COALESCE(
                (SELECT added_count FROM changes),
                CASE WHEN EXISTS (
                    SELECT 1 FROM designer.published_apps_counts
                    WHERE environment = @environment AND counted_on < @counted_on
                ) THEN cardinality(@apps) ELSE 0 END
            ),
            COALESCE((SELECT removed_count FROM changes), 0),
            @apps
        )
        ON CONFLICT (environment, counted_on, org) DO UPDATE SET
            counted_at = EXCLUDED.counted_at,
            app_count = EXCLUDED.app_count,
            added_count = EXCLUDED.added_count,
            removed_count = EXCLUDED.removed_count,
            apps = EXCLUDED.apps
        """;

    private const string RemoveOldAppNamesSql = """
        UPDATE designer.published_apps_counts AS old
        SET apps = ARRAY[]::character varying[]
        WHERE old.counted_on < @app_names_before
            AND cardinality(old.apps) > 0
            AND EXISTS (
                SELECT 1 FROM designer.published_apps_counts AS newer
                WHERE newer.org = old.org
                    AND newer.environment = old.environment
                    AND newer.counted_on > old.counted_on
            )
        """;

    private readonly DesignerdbContext _dbContext;

    /// <summary>
    /// Initializes a new instance of the <see cref="PublishedAppsRepository"/> class.
    /// </summary>
    public PublishedAppsRepository(DesignerdbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc />
    public async Task Upsert(PublishedAppsSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var apps = snapshot.Apps.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        await _dbContext.Database.ExecuteSqlRawAsync(
            UpsertSql,
            [
                new NpgsqlParameter("org", NpgsqlDbType.Varchar) { Value = snapshot.Org },
                new NpgsqlParameter("environment", NpgsqlDbType.Varchar) { Value = snapshot.Environment },
                new NpgsqlParameter("counted_on", NpgsqlDbType.Date) { Value = snapshot.CountedOn },
                new NpgsqlParameter("counted_at", NpgsqlDbType.TimestampTz)
                {
                    Value = snapshot.CountedAt.ToUniversalTime(),
                },
                new NpgsqlParameter("apps", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = apps },
            ],
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PublishedAppsDailyCount>> GetDailyCounts(
        string environment,
        DateOnly from,
        CancellationToken cancellationToken = default
    )
    {
        return await _dbContext
            .PublishedAppsCounts.AsNoTracking()
            .Where(c => c.Environment == environment && c.CountedOn >= from)
            .OrderBy(c => c.CountedOn)
            .ThenBy(c => c.Org)
            .Select(c => new PublishedAppsDailyCount
            {
                Org = c.Org,
                CountedOn = c.CountedOn,
                CountedAt = c.CountedAt,
                AppCount = c.AppCount,
                AddedCount = c.AddedCount,
                RemovedCount = c.RemovedCount,
            })
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetCountedServiceOwners(
        string environment,
        DateOnly countedOn,
        CancellationToken cancellationToken = default
    )
    {
        return await _dbContext
            .PublishedAppsCounts.AsNoTracking()
            .Where(c => c.Environment == environment && c.CountedOn == countedOn)
            .Select(c => c.Org)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetServiceOwnersWithApps(
        string environment,
        CancellationToken cancellationToken = default
    )
    {
        var counts = _dbContext.PublishedAppsCounts.AsNoTracking().Where(c => c.Environment == environment);
        return await counts
            .Where(c => c.AppCount > 0 && c.CountedOn == counts.Where(o => o.Org == c.Org).Max(o => o.CountedOn))
            .Select(c => c.Org)
            .OrderBy(org => org)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task RemoveOldData(
        DateOnly countsBefore,
        DateOnly appNamesBefore,
        CancellationToken cancellationToken = default
    )
    {
        await _dbContext
            .PublishedAppsCounts.Where(c => c.CountedOn < countsBefore)
            .ExecuteDeleteAsync(cancellationToken);

        await _dbContext.Database.ExecuteSqlRawAsync(
            RemoveOldAppNamesSql,
            [new NpgsqlParameter("app_names_before", NpgsqlDbType.Date) { Value = appNamesBefore }],
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async Task<DateOnly?> GetLatestCountedOn(string environment, CancellationToken cancellationToken = default)
    {
        return await _dbContext
            .PublishedAppsCounts.AsNoTracking()
            .Where(c => c.Environment == environment)
            .MaxAsync(c => (DateOnly?)c.CountedOn, cancellationToken);
    }
}
