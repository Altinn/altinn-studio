namespace Altinn.Studio.Cli.Upgrade;

/// <summary>How a finding affects an upgrade, independent of how a client renders it.</summary>
public enum UpgradeSeverity
{
    Info,
    Review,
    Manual,
    Error,
}

/// <summary>
/// One decision or outcome. Code and ActionId are stable across wording changes. A usage of an
/// affected API belongs to the evidence for this decision, rather than a warning in its own right.
/// </summary>
public sealed record UpgradeFinding(
    string Code,
    string Topic,
    string ActionId,
    string Subject,
    UpgradeSeverity Severity,
    string Title,
    string Guidance,
    IReadOnlyList<UpgradeEvidence> Evidence
)
{
    /// <summary>The producing rule, shared with progress, steps and changed file owners.</summary>
    public string? RuleId { get; init; }
}

/// <summary>A repository-relative location. Line is one-based, or zero for a whole file.</summary>
public sealed record UpgradeEvidence(string Path, int Line, string Symbol)
{
    internal static UpgradeEvidence InApp(string relativePath, int line, string symbol) =>
        new("App/" + relativePath.Replace(System.IO.Path.DirectorySeparatorChar, '/'), line, symbol);
}
