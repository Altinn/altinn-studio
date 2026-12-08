namespace Altinn.Studio.Designer.Services.Models;

/// <summary>
/// What one run of the repository cleanup did: the inactive repositories it found, deleted, failed to delete and
/// skipped, and the leftover folders it deleted and failed to delete.
/// </summary>
public record RepositoryCleanupResult(
    int Candidates,
    int Deleted,
    int Failed,
    int Skipped,
    int LeftoversDeleted,
    int LeftoversFailed
);
