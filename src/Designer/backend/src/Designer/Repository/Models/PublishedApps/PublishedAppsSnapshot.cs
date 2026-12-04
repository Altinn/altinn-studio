using System;
using System.Collections.Generic;

namespace Altinn.Studio.Designer.Repository.Models.PublishedApps;

/// <summary>
/// The apps of a service owner that ran in an environment when they were counted on a day.
/// </summary>
public sealed class PublishedAppsSnapshot
{
    public required string Org { get; init; }
    public required string Environment { get; init; }
    public required DateOnly CountedOn { get; init; }
    public required DateTimeOffset CountedAt { get; init; }
    public required IReadOnlyList<string> Apps { get; init; }
}
