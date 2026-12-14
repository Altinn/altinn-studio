namespace Altinn.Studio.Designer.Services.Models;

/// <summary>
/// What one run of repacking the local clones did: the clones it looked at, those it repacked, those where the repack
/// failed, those it skipped because they were locked, and those past the run's limit that still need a repack.
/// </summary>
public record RepositoryRepackResult(int Repositories, int Repacked, int Failed, int Skipped, int Remaining);
