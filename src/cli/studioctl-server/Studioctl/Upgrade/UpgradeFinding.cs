namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// One decision or outcome. Code and ActionId are stable across wording changes. A usage of an
/// affected API belongs to the evidence for this decision, rather than a warning in its own right.
/// </summary>
internal sealed record UpgradeFinding(
    string Code,
    string Topic,
    string ActionId,
    string Subject,
    string Severity,
    string Title,
    string Guidance,
    IReadOnlyList<UpgradeEvidence> Evidence
);

/// <summary>A repository-relative location. Line is one-based, or zero for a whole file.</summary>
internal sealed record UpgradeEvidence(string Path, int Line, string Symbol)
{
    public static UpgradeEvidence InApp(string relativePath, int line, string symbol) =>
        new("App/" + relativePath.Replace(System.IO.Path.DirectorySeparatorChar, '/'), line, symbol);
}
