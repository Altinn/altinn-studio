using System;

namespace Altinn.Studio.Designer.Repository.ORMImplementation.Models;

public sealed class PublishedAppsCountDbModel
{
    public required string Org { get; set; }
    public required string Environment { get; set; }
    public DateOnly CountedOn { get; set; }
    public DateTimeOffset CountedAt { get; set; }
    public int AppCount { get; set; }
    public int AddedCount { get; set; }
    public int RemovedCount { get; set; }

    /// <summary>
    /// The names of the counted apps, which the next count is compared with.
    /// </summary>
    public required string[] Apps { get; set; }
}
