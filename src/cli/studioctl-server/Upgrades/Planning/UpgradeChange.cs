namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>One net file change. Null hashes denote absent files. Owners are ordered by first contribution.</summary>
internal sealed record UpgradeChange(string Path, string? BeforeHash, string? AfterHash)
{
    /// <summary>Verify the resulting file or deletion before acting on it, for example before staging it.</summary>
    public bool MatchesProposedContent(string projectFolder)
    {
        var file = SafePath.Resolve(projectFolder, Path);
        return !Directory.Exists(file) && UpgradeWorkspace.Hash(file) == AfterHash;
    }

    public IReadOnlyList<string> Owners { get; init; } = [];
    public string Operation =>
        (BeforeHash, AfterHash) switch
        {
            (null, _) => "create",
            (_, null) => "delete",
            _ => "replace",
        };
}
