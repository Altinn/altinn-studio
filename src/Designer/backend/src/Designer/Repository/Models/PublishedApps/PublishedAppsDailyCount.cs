using System;

namespace Altinn.Studio.Designer.Repository.Models.PublishedApps;

/// <summary>
/// A stored count without the app names, which only the next count needs.
/// </summary>
public sealed class PublishedAppsDailyCount
{
    public required string Org { get; init; }
    public required DateOnly CountedOn { get; init; }
    public required DateTimeOffset CountedAt { get; init; }
    public required int AppCount { get; init; }
    public required int AddedCount { get; init; }
    public required int RemovedCount { get; init; }
}
