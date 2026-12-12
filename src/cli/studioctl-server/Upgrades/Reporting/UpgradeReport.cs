using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// The observations in this run, in completion order. The writer records a whole immutable
/// step at a time. A consumer can observe it live or read the same step from the plan later.
/// </summary>
internal sealed class UpgradeReport
{
    private readonly List<UpgradeStep> _steps = [];
    private readonly Dictionary<string, ImmutableArray<string>> _blocked = new(StringComparer.Ordinal);

    private readonly HashSet<string> _applicationBlockers = new(StringComparer.Ordinal);

    public UpgradeTrace Trace { get; init; } = new();
    internal UpgradeFinding? Problem { get; set; }
    public UpgradeLibrary Library { get; set; } = new();

    public UpgradeCheck Analysis { get; set; } = new("analysis", UpgradeCheckStatus.NotRun);
    public UpgradeCheck Restore { get; set; } = new("restore", UpgradeCheckStatus.NotRun);
    public bool CanApply => _applicationBlockers.Count == 0;

    internal void Withhold(string rule) => _applicationBlockers.Add(rule);

    internal IReadOnlyDictionary<string, ImmutableArray<string>> Blocked => _blocked;

    internal void Block(string rule, ImmutableArray<string> causes) => _blocked.Add(rule, causes);

    internal IEnumerable<UpgradeCheck> BlockedChecks
    {
        get
        {
            var groups = _blocked
                .SelectMany(pair => pair.Value.Select(cause => (Cause: cause, Rule: pair.Key)))
                .ToLookup(pair => pair.Cause, pair => pair.Rule, StringComparer.Ordinal);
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

    public IEnumerable<UpgradeFinding> Findings => _steps.SelectMany(step => step.Findings);

    public IReadOnlyList<UpgradeStep> Steps => _steps.AsReadOnly();

    internal UpgradeStep Record(string ruleId, MigrationResult result)
    {
        var step = new UpgradeStep(ruleId, result);
        _steps.Add(step);
        return step;
    }
}
