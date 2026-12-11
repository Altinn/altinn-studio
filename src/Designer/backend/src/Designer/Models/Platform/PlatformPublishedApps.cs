using System;
using System.Collections.Generic;

namespace Altinn.Studio.Designer.Models.Platform;

/// <summary>
/// How many apps every service owner has published in an environment, and how the total has developed.
/// </summary>
public sealed class PlatformPublishedApps
{
    /// <summary>
    /// The environment the counts are from.
    /// </summary>
    public required string Environment { get; init; }

    /// <summary>
    /// When the apps were last counted, or null when nothing is counted yet.
    /// </summary>
    public DateTimeOffset? CountedAt { get; init; }

    /// <summary>
    /// The first day of <see cref="History"/>, which the change of each service owner is measured from. It is
    /// later than the requested period when counting started inside the period.
    /// </summary>
    public DateOnly? PeriodStart { get; init; }

    /// <summary>
    /// Whether the counts reach back to the start of the requested period. When false, the totals and changes
    /// are for the time from <see cref="PeriodStart"/> only.
    /// </summary>
    public bool CoversPeriod { get; init; }

    /// <summary>
    /// The number of published apps of all service owners at the latest count.
    /// </summary>
    public required int AppCount { get; init; }

    /// <summary>
    /// The service owners that have a count that is still valid.
    /// </summary>
    public required IReadOnlyList<ServiceOwnerPublishedApps> ServiceOwners { get; init; }

    /// <summary>
    /// The total of each day from <see cref="PeriodStart"/> to the latest count.
    /// </summary>
    public required IReadOnlyList<PublishedAppsDay> History { get; init; }
}

/// <summary>
/// The published apps of one service owner.
/// </summary>
public sealed class ServiceOwnerPublishedApps
{
    /// <summary>
    /// The short name of the service owner.
    /// </summary>
    public required string Org { get; init; }

    /// <summary>
    /// The number of apps at the service owner's latest count.
    /// </summary>
    public required int AppCount { get; init; }

    /// <summary>
    /// The day the apps were counted, unlike the days of the history. It is before the latest count when the
    /// service owner's environment did not answer the last time.
    /// </summary>
    public required DateOnly CountedOn { get; init; }

    /// <summary>
    /// The count at <see cref="PlatformPublishedApps.PeriodStart"/>, or null when the service owner had no
    /// count then.
    /// </summary>
    public int? AppCountAtPeriodStart { get; init; }
}

/// <summary>
/// The published apps of all service owners on one day.
/// </summary>
public sealed class PublishedAppsDay
{
    /// <summary>
    /// The day the numbers describe: the day before the night the apps were counted.
    /// </summary>
    public required DateOnly Date { get; init; }

    /// <summary>
    /// The number of apps at the end of the day, with a service owner's previous count standing in when it was
    /// not counted the night after.
    /// </summary>
    public required int AppCount { get; init; }

    /// <summary>
    /// The apps that were new that day: counted the night after and not in the same service owner's previous
    /// count. The apps of the very first count in the environment are not new.
    /// </summary>
    public required int AddedCount { get; init; }

    /// <summary>
    /// The apps that were taken down that day: in a service owner's previous count and gone the night after.
    /// </summary>
    public required int RemovedCount { get; init; }

    /// <summary>
    /// The service owners with apps that were not counted the night after this day, because their environment
    /// did not answer. Their latest earlier count stands in for them in <see cref="AppCount"/>.
    /// </summary>
    public IReadOnlyList<string> NotCounted { get; init; } = [];
}
