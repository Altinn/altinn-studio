namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Accumulates decisions in the order in which the rule discovers them.</summary>
internal sealed class MigrationLog
{
    private readonly List<UpgradeFinding> _findings = [];

    public MigrationResult Result => new(_findings);

    public void Add(UpgradeFinding finding) => _findings.Add(finding);

    public void AddRange(IEnumerable<UpgradeFinding> findings) => _findings.AddRange(findings);
}
