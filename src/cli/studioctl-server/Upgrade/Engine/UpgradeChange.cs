namespace Altinn.Studio.Cli.Upgrade;

/// <summary>One net file change. Null hashes denote absent files. Owners are ordered by first contribution.</summary>
internal sealed record UpgradeChange(string Path, string? BeforeHash, string? AfterHash)
{
    public IReadOnlyList<string> Owners { get; init; } = [];
    public string Operation =>
        (BeforeHash, AfterHash) switch
        {
            (null, _) => "create",
            (_, null) => "delete",
            _ => "replace",
        };
}
