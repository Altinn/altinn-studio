using System;
using System.Collections.Generic;

namespace Altinn.Studio.Designer.Models.Platform;

/// <summary>
/// How many apps every service owner has published in an environment, and how the total has developed.
/// </summary>
public sealed class PlatformPublishedApps
{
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

    public required int AppCount { get; init; }
    public required IReadOnlyList<ServiceOwnerPublishedApps> ServiceOwners { get; init; }
    public required IReadOnlyList<PublishedAppsDay> History { get; init; }
}

public sealed class ServiceOwnerPublishedApps
{
    public required string Org { get; init; }
    public required int AppCount { get; init; }

    /// <summary>
    /// The day <see cref="AppCount"/> is from. It is before the latest count when the service owner's
    /// environment did not answer the last time.
    /// </summary>
    public required DateOnly CountedOn { get; init; }

    /// <summary>
    /// The count at <see cref="PlatformPublishedApps.PeriodStart"/>, or null when the service owner had no
    /// count then.
    /// </summary>
    public int? AppCountAtPeriodStart { get; init; }
}

public sealed class PublishedAppsDay
{
    public required DateOnly Date { get; init; }
    public required int AppCount { get; init; }
    public required int AddedCount { get; init; }
    public required int RemovedCount { get; init; }
}
