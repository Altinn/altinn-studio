namespace Altinn.Studio.Designer.Services.Models;

/// <summary>
/// What one run of git gc over the local clones did: the clones it looked at, those it ran git gc in, where git gc
/// failed, those it skipped because they were locked, and those past the run's limit that still need it.
/// </summary>
public record RepositoryGcResult(int Repositories, int Collected, int Failed, int Skipped, int Remaining);
