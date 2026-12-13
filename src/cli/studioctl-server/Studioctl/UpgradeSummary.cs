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
        UpgradeFinding? problem = null,
        UpgradeCheck? failure = null
    )
    {
        Target = target;
        Outcome = outcome;
        Assessment = plan?.Assessment;
        Problem = problem ?? Assessment?.Problem;
        Operations = report.Operations;
        var checks = Assessment?.Checks ?? report.Checks.ToImmutableArray();
        Checks = failure is null ? checks : checks.Append(failure).ToImmutableArray();
        if (plan is null)
            return;

        var applied = plan.AppliedPaths.ToHashSet(StringComparer.Ordinal);
        Changes = plan
            .Assessment.Changes.Select(change => new UpgradeReceipt(
                change,
                applied.Contains(change.Path),
                staged?.Contains(change.Path) == true
            ))
            .ToImmutableArray();
    }

    public UpgradeTarget Target { get; }
    public UpgradeOutcome Outcome { get; }
    public UpgradeAssessment? Assessment { get; }
    public UpgradeFinding? Problem { get; }
    public IReadOnlyList<UpgradeReceipt> Changes { get; } = [];
    public IReadOnlyList<UpgradeCheck> Checks { get; }
    public IReadOnlyList<UpgradeProgress> Operations { get; }
    public IReadOnlyList<UpgradeFinding> Findings => Assessment?.Findings ?? [];
    internal UpgradeStep? StagingStep => Operations.LastOrDefault(op => op.Operation == UpgradeOperation.Stage)?.Step;
    public UpgradeFinding? Staging => StagingStep?.Findings.Single();
}

internal sealed record GitDiagnostic(string Diagnostic) : UpgradeDetail;

/// <summary>Records host actions separately from the immutable proposal supplied by the engine.</summary>
internal sealed record UpgradeReceipt(UpgradeChange Proposal, bool Applied, bool Staged)
{
    public string Path => Proposal.Path;
}
