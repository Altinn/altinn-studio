using System;

namespace Altinn.Studio.Designer.Repository.Models.PublishedApps;

/// <summary>
/// A stored count without the app names, which only the next count needs.
/// </summary>
public sealed class PublishedAppsDailyCount
{
    /// <summary>
    /// The short name of the service owner.
    /// </summary>
    public required string Org { get; init; }

    /// <summary>
    /// The UTC day the count is for.
    /// </summary>
    public required DateOnly CountedOn { get; init; }

    /// <summary>
    /// When the apps were counted.
    /// </summary>
    public required DateTimeOffset CountedAt { get; init; }

    /// <summary>
    /// The number of apps.
    /// </summary>
    public required int AppCount { get; init; }

    /// <summary>
    /// The number of apps that were not in the previous count.
    /// </summary>
    public required int AddedCount { get; init; }

    /// <summary>
    /// The number of apps of the previous count that are gone.
    /// </summary>
    public required int RemovedCount { get; init; }
}
