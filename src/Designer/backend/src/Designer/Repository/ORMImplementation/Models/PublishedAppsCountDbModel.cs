using System;

namespace Altinn.Studio.Designer.Repository.ORMImplementation.Models;

/// <summary>
/// A row of designer.published_apps_counts: the count of one service owner in one environment on one day.
/// </summary>
public sealed class PublishedAppsCountDbModel
{
    /// <summary>
    /// The short name of the service owner.
    /// </summary>
    public required string Org { get; set; }

    /// <summary>
    /// The environment the apps were counted in.
    /// </summary>
    public required string Environment { get; set; }

    /// <summary>
    /// The UTC day the count is for.
    /// </summary>
    public DateOnly CountedOn { get; set; }

    /// <summary>
    /// When the apps were counted.
    /// </summary>
    public DateTimeOffset CountedAt { get; set; }

    /// <summary>
    /// The number of apps.
    /// </summary>
    public int AppCount { get; set; }

    /// <summary>
    /// The number of apps that were not in the previous count.
    /// </summary>
    public int AddedCount { get; set; }

    /// <summary>
    /// The number of apps of the previous count that are gone.
    /// </summary>
    public int RemovedCount { get; set; }

    /// <summary>
    /// The names of the counted apps. The next count is compared with them, and they are kept as a record of
    /// when each app was published.
    /// </summary>
    public required string[] Apps { get; set; }
}
