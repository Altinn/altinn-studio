using System;
using System.Collections.Generic;

namespace Altinn.Studio.Designer.Repository.Models.PublishedApps;

/// <summary>
/// The apps of a service owner that ran in an environment when they were counted on a day.
/// </summary>
public sealed class PublishedAppsSnapshot
{
    /// <summary>
    /// The short name of the service owner.
    /// </summary>
    public required string Org { get; init; }

    /// <summary>
    /// The environment the apps were counted in.
    /// </summary>
    public required string Environment { get; init; }

    /// <summary>
    /// The UTC day the count is for.
    /// </summary>
    public required DateOnly CountedOn { get; init; }

    /// <summary>
    /// When the apps were counted.
    /// </summary>
    public required DateTimeOffset CountedAt { get; init; }

    /// <summary>
    /// The names of the apps.
    /// </summary>
    public required IReadOnlyList<string> Apps { get; init; }
}
