using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Repository.Models.PublishedApps;

namespace Altinn.Studio.Designer.Repository;

public interface IPublishedAppsRepository
{
    /// <summary>
    /// Stores the count of a day. Apps that are new or gone since the service owner's previous count in the
    /// environment are stored as added and removed. Counting the same day again replaces the count.
    /// </summary>
    Task UpsertAsync(PublishedAppsSnapshot snapshot, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the counts of every service owner in an environment from a day and onwards, oldest first.
    /// </summary>
    Task<IReadOnlyList<PublishedAppsDailyCount>> GetDailyCountsAsync(
        string environment,
        DateOnly from,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the most recent stored app count of a service owner in an environment, or null when none is stored.
    /// </summary>
    Task<int?> GetLatestAppCountAsync(string org, string environment, CancellationToken cancellationToken = default);

    Task<DateOnly?> GetLatestCountedOnAsync(string environment, CancellationToken cancellationToken = default);
}
