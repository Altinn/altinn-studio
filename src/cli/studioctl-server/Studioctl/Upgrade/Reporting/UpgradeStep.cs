using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>An immutable result for one completed rule without the proposed file contents.</summary>
internal sealed class UpgradeStep
{
    internal UpgradeStep(Migration rule, MigrationResult result)
        : this(rule.Id, rule.Name, result, rule.CleanMessage, rule.OmitWhenEmpty) { }

    internal UpgradeStep(
        string ruleId,
        string name,
        MigrationResult result,
        string cleanMessage = "No changes",
        bool omitWhenEmpty = false
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RuleId = ruleId;
        Name = name;
        CleanMessage = cleanMessage;
        OmitWhenEmpty = omitWhenEmpty;
        Status = result.Status;
        EditCount = result.Edits.Count;
        Findings = result.Findings.Select(f => f with { RuleId = ruleId }).ToImmutableArray();
    }

    public string RuleId { get; }
    public string Name { get; }
    public string CleanMessage { get; }
    public bool OmitWhenEmpty { get; }
    public MigrationStatus Status { get; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    public int EditCount { get; }
    public bool IsUnchanged => EditCount == 0 && Findings.All(f => f.Kind == UpgradeFindingKind.Unchanged);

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
