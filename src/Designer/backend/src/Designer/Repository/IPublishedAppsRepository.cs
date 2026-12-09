using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;

namespace Altinn.Studio.Designer.Repository;

/// <summary>
/// Stores and reads the nightly counts of published apps per service owner and environment.
/// </summary>
public interface IPublishedAppsRepository
{
    /// <summary>
    /// Stores the count of a day. Apps that are new or gone since the service owner's previous count in the
    /// environment are stored as added and removed. All apps of a service owner without a previous count are
    /// added, except on the first day anything is counted in the environment. Counting the same day again
    /// replaces the count.
    /// </summary>
    Task Upsert(PublishedAppsSnapshot snapshot, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the counts of every service owner in an environment from a day and onwards, oldest first.
    /// </summary>
    Task<IReadOnlyList<PublishedAppsDailyCount>> GetDailyCounts(
        string environment,
        DateOnly from,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the service owners that have a count in an environment on a day.
    /// </summary>
    Task<IReadOnlyList<string>> GetCountedServiceOwners(
        string environment,
        DateOnly countedOn,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the service owners whose most recent stored count in an environment has apps.
    /// </summary>
    Task<IReadOnlyList<string>> GetServiceOwnersWithApps(
        string environment,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Deletes the counts from before a day, and empties the app names of the counts from before another day.
    /// The latest count of a service owner in an environment keeps its names, since the next count is compared
    /// with them.
    /// </summary>
    Task RemoveOldData(DateOnly countsBefore, DateOnly appNamesBefore, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the latest day any service owner was counted in an environment, or null when none is stored.
    /// </summary>
    Task<DateOnly?> GetLatestCountedOn(string environment, CancellationToken cancellationToken = default);
}
