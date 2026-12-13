using System.Collections.Immutable;
using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>
/// The host outcome can differ from the planning outcome. Snapshot the receipts even on failure.
/// The completed operations already hold every step, including the result of Git staging.
/// </summary>
internal sealed class UpgradeSummary
{
    internal UpgradeSummary(
        UpgradeTarget target,
        UpgradeOutcome outcome,
        UpgradeReport report,
        UpgradePlan? plan = null,
        IReadOnlySet<string>? staged = null,
        UpgradeFinding? problem = null
    )
    {
        Target = target;
        Outcome = outcome;
        PlanOutcome = plan?.Outcome;
        MigrationBlocked = plan?.MigrationBlocked ?? false;
        Problem = problem ?? plan?.Problem;
        Operations = report.Operations;
        Steps = plan?.Steps ?? [];
        Findings = plan?.Findings ?? [];
        if (plan is null)
            return;

        var applied = plan.AppliedPaths.ToHashSet(StringComparer.Ordinal);
        Changes = plan
            .Changes.Select(change => new UpgradeReceipt(
                change,
                applied.Contains(change.Path),
                staged?.Contains(change.Path) == true
            ))
            .ToImmutableArray();
    }

    public UpgradeTarget Target { get; }
    public UpgradeOutcome Outcome { get; }
    public UpgradeOutcome? PlanOutcome { get; }
    public bool MigrationBlocked { get; }
    public UpgradeFinding? Problem { get; }
    public IReadOnlyList<UpgradeReceipt> Changes { get; } = [];
    public IReadOnlyList<UpgradeProgress> Operations { get; }
    public IReadOnlyList<UpgradeStep> Steps { get; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    internal UpgradeStep? StagingStep => Operations.LastOrDefault(op => op.Operation == UpgradeOperation.Stage)?.Step;
    public UpgradeFinding? Staging => StagingStep?.Findings.Single();
}

/// <summary>Records host actions separately from the immutable proposal supplied by the engine.</summary>
internal sealed record UpgradeReceipt(UpgradeChange Proposal, bool Applied, bool Staged)
{
    public string Path => Proposal.Path;
}
