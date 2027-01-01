using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models.Platform;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Builds the platform view of published apps from the stored nightly counts.
/// </summary>
public sealed class PlatformPublishedAppsService : IPlatformPublishedAppsService
{
    /// <summary>
    /// How long a count stands in for the days after it. A night where a service owner's environment does not
    /// answer would otherwise show as a dip in the total. After this many days the service owner is left out.
    /// </summary>
    public const int CountValidDays = 7;

    private readonly IPublishedAppsRepository _publishedAppsRepository;

    // The apps are counted early in the night, so a count shows the apps at the end of the day before, and the
    // apps that are new or gone since the previous count changed during that day.
    private static DateOnly DayTheCountDescribes(DateOnly countedOn) => countedOn.AddDays(-1);

    /// <summary>
    /// Initializes a new instance of the <see cref="PlatformPublishedAppsService"/> class.
    /// </summary>
    public PlatformPublishedAppsService(IPublishedAppsRepository publishedAppsRepository)
    {
        _publishedAppsRepository = publishedAppsRepository;
    }

    /// <inheritdoc />
    public async Task<PlatformPublishedApps> GetPublishedApps(
        string environment,
        int months,
        CancellationToken cancellationToken = default
    )
    {
        var latest = await _publishedAppsRepository.GetLatestCountedOn(environment, cancellationToken);
        if (latest is null)
        {
            return new PlatformPublishedApps
            {
                Environment = environment,
                AppCount = 0,
                ServiceOwners = [],
                History = [],
            };
        }

        var requestedStart = latest.Value.AddMonths(-months);
        var counts = await _publishedAppsRepository.GetDailyCounts(
            environment,
            requestedStart.AddDays(-CountValidDays),
            cancellationToken
        );

        // Counts from just before the period still stand in on its first days.
        var firstCountedOn = counts[0].CountedOn;
        var periodStart = firstCountedOn > requestedStart ? firstCountedOn : requestedStart;
        var countsByOrg = counts
            .GroupBy(c => c.Org, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var changesByDay = counts
            .GroupBy(c => c.CountedOn)
            .ToDictionary(
                group => group.Key,
                group => (Added: group.Sum(c => c.AddedCount), Removed: group.Sum(c => c.RemovedCount))
            );

        var history = new List<PublishedAppsDay>();
        var positions = countsByOrg.Keys.ToDictionary(org => org, _ => -1, StringComparer.Ordinal);
        var atPeriodStart = new Dictionary<string, PublishedAppsDailyCount>(StringComparer.Ordinal);
        var atLatest = new Dictionary<string, PublishedAppsDailyCount>(StringComparer.Ordinal);
        for (var day = periodStart; day <= latest.Value; day = day.AddDays(1))
        {
            var total = 0;
            var notCounted = new List<string>();
            foreach (var (org, orgCounts) in countsByOrg)
            {
                var position = positions[org];
                while (position + 1 < orgCounts.Count && orgCounts[position + 1].CountedOn <= day)
                {
                    position++;
                }
                positions[org] = position;

                if (position < 0 || day.DayNumber - orgCounts[position].CountedOn.DayNumber > CountValidDays)
                {
                    continue;
                }

                var current = orgCounts[position];
                total += current.AppCount;
                // Without apps there is nothing borrowed in the total, and it is most often a service owner that
                // has left the environment.
                if (current.CountedOn < day && current.AppCount > 0)
                {
                    notCounted.Add(org);
                }
                if (day == periodStart)
                {
                    atPeriodStart[org] = current;
                }
                // A count without apps that is not from the latest night is a service owner that has left the
                // environment, or one with nothing to show that did not answer. Neither belongs in the list.
                if (day == latest.Value && (current.AppCount > 0 || current.CountedOn == latest.Value))
                {
                    atLatest[org] = current;
                }
            }

            var changes = changesByDay.GetValueOrDefault(day);
            history.Add(
                new PublishedAppsDay
                {
                    Date = DayTheCountDescribes(day),
                    AppCount = total,
                    AddedCount = changes.Added,
                    RemovedCount = changes.Removed,
                    NotCounted = notCounted.Order(StringComparer.Ordinal).ToList(),
                }
            );
        }

        return new PlatformPublishedApps
        {
            Environment = environment,
            CountedAt = counts.Where(c => c.CountedOn == latest.Value).Max(c => c.CountedAt),
            PeriodStart = DayTheCountDescribes(periodStart),
            CoversPeriod = firstCountedOn <= requestedStart,
            AppCount = history[^1].AppCount,
            ServiceOwners = atLatest
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new ServiceOwnerPublishedApps
                {
                    Org = entry.Key,
                    AppCount = entry.Value.AppCount,
                    CountedOn = entry.Value.CountedOn,
                    AppCountAtPeriodStart = atPeriodStart.TryGetValue(entry.Key, out var start) ? start.AppCount : null,
                })
                .ToList(),
            History = history,
        };
    }
}
