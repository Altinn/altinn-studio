namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The checks and publication constraints for one proposed upgrade. The trace holds the
/// terminal observation for every operation. Only operations with a result contribute findings.
/// </summary>
internal sealed class UpgradeReport
{
    private readonly HashSet<string> _applicationBlockers = new(StringComparer.Ordinal);

    public UpgradeTrace Trace { get; init; } = new();
    internal UpgradeFinding? Problem { get; set; }
    public UpgradeLibrary Library { get; set; } = new();

    public UpgradeCheck Analysis { get; set; } = new("analysis", UpgradeCheckStatus.NotRun);
    public UpgradeCheck Restore { get; set; } = new("restore", UpgradeCheckStatus.NotRun);
    public bool CanApply => _applicationBlockers.Count == 0;

    internal IEnumerable<UpgradeCheck> Checks
    {
        get
        {
            yield return Analysis;
            yield return Restore;
            yield return new UpgradeCheck("build", UpgradeCheckStatus.NotRun);
            foreach (var blocked in BlockedChecks)
                yield return blocked;
        }
    }

    internal void Withhold(string rule) => _applicationBlockers.Add(rule);

    internal IEnumerable<UpgradeCheck> BlockedChecks
    {
        get
        {
            var groups = BlockedRules().ToLookup(pair => pair.Cause, pair => pair.Rule, StringComparer.Ordinal);
            foreach (
                var blocker in _applicationBlockers.Union(groups.Select(group => group.Key), StringComparer.Ordinal)
            )
            {
                var scope = _applicationBlockers.Contains(blocker) ? "migration" : "rules";
                yield return new UpgradeCheck(scope, UpgradeCheckStatus.Blocked)
                {
                    BlockedBy = [blocker],
                    BlockedRules = [.. groups[blocker]],
                };
            }
        }
    }

    private IEnumerable<(string Cause, string Rule)> BlockedRules()
    {
        foreach (var operation in Trace.Outcomes)
        {
            if (operation is not { Operation: UpgradeOperation.RunRule, RuleId: { } rule })
                continue;
            foreach (var cause in operation.BlockedBy)
                yield return (cause, rule);
        }
    }

    public IEnumerable<UpgradeFinding> Findings => Steps.SelectMany(step => step.Findings);

    public IReadOnlyList<UpgradeStep> Steps =>
        [.. Trace.Outcomes.Select(operation => operation.Step).OfType<UpgradeStep>()];
}
