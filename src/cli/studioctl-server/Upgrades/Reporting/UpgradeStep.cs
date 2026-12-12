using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// A group of findings within a rule that shares its edit batch with other checks.
/// An empty group records that the check ran and found nothing to change.
/// </summary>
internal sealed class UpgradePart
{
    internal UpgradePart(string id, IEnumerable<UpgradeFinding> findings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Findings = findings.Select(f => f.PartId == id ? f : f with { PartId = id }).ToImmutableArray();
    }

    internal string Id { get; }
    internal IReadOnlyList<UpgradeFinding> Findings { get; }
    internal bool IsUnchanged => Findings.All(f => f.Disposition == UpgradeDisposition.Unchanged);
}

/// <summary>
/// An immutable result without the proposed file contents. Findings are ordered by part, then by
/// decision. Both views share the same observations, including the source locations for each decision.
/// </summary>
internal sealed class UpgradeStep
{
    internal UpgradeStep(string ruleId, MigrationResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        RuleId = ruleId;
        Status = result.Status;
        EditCount = result.Edits.Count;
        UpgradeFinding Attach(UpgradeFinding finding) => finding with { RuleId = ruleId };

        if (result.Parts.Count == 0)
        {
            Findings = result.Findings.Select(Attach).ToImmutableArray();
            return;
        }

        Parts = result.Parts.Select(part => new UpgradePart(part.Id, part.Findings.Select(Attach))).ToImmutableArray();
        Findings = Parts.SelectMany(part => part.Findings).ToImmutableArray();
    }

    public string RuleId { get; }
    public MigrationStatus Status { get; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    public IReadOnlyList<UpgradePart> Parts { get; } = [];
    public int EditCount { get; }
    public bool IsUnchanged => EditCount == 0 && Findings.All(f => f.Disposition == UpgradeDisposition.Unchanged);

    internal UpgradeActivityState State =>
        Status switch
        {
            MigrationStatus.Failed => UpgradeActivityState.Failed,
            MigrationStatus.Unavailable => UpgradeActivityState.Unavailable,
            MigrationStatus.Manual => UpgradeActivityState.Manual,
            _ when IsUnchanged => UpgradeActivityState.Skipped,
            _ => UpgradeActivityState.Completed,
        };
}
