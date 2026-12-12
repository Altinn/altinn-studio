using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Why a message is being shown. Rendering - color, label, layout - is the CLI's job; this only says
/// what the message means.
/// </summary>
internal enum UpgradeMessageStatus
{
    /// <summary>Neutral information, such as a count or a statistic.</summary>
    Info,

    /// <summary>A migration operation was applied, or a check ran and found nothing wrong.</summary>
    Ok,

    /// <summary>A migration that was not needed for this app.</summary>
    Skip,

    /// <summary>Something the user should look at, but the upgrade did what it could.</summary>
    Warning,

    /// <summary>The upgrade could not do this automatically; the user has to finish it by hand.</summary>
    Todo,

    /// <summary>
    /// The migration failed and its candidate cannot be applied.
    /// </summary>
    Failed,
}

/// <summary>One reported message: a single line of text plus why it is being shown.</summary>
internal sealed record UpgradeMessage(string Text, UpgradeMessageStatus Status);

/// <summary>One migration step and everything it reported, in emission order.</summary>
internal sealed record UpgradeStep(
    string Name,
    IReadOnlyList<UpgradeMessage> Messages,
    bool Structured = false,
    string? RuleId = null
)
{
    internal IReadOnlyList<UpgradeFinding> Findings { get; init; } = [];

    internal static UpgradeStep Part(string id, IReadOnlyList<UpgradeFinding> findings) =>
        new(id, [], true, id)
        {
            IsUnchanged = findings.Count == 0,
            Findings = findings.Select(finding => finding with { PartId = id }).ToImmutableArray(),
        };

    internal bool IsUnchanged { get; init; }
    internal IReadOnlyList<UpgradeStep> Parts { get; init; } = [];
}

/// <summary>
/// Collects the structured result of an upgrade run: every step in the order it began, each with the
/// messages it reported.
/// </summary>
/// <remarks>Not thread-safe: an upgrade run reports its steps and messages sequentially.</remarks>
internal sealed class UpgradeReport
{
    private readonly List<StepState> _steps = [];
    private readonly Dictionary<string, ImmutableArray<string>> _blocked = new(StringComparer.Ordinal);

    private readonly HashSet<string> _applicationBlockers = new(StringComparer.Ordinal);

    public UpgradeTrace Trace { get; init; } = new();
    internal UpgradeFinding? Problem { get; set; }

    public UpgradeCheck Analysis { get; set; } = new("analysis", "not run");
    public UpgradeCheck Restore { get; set; } = new("restore", "not run");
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
                yield return new UpgradeCheck(scope, "blocked")
                {
                    BlockedBy = [blocker],
                    BlockedRules = groups[blocker].ToImmutableArray(),
                };
            }
        }
    }

    /// <summary>Structured decisions from migrated steps, in their original order.</summary>
    public IReadOnlyList<UpgradeFinding> Findings => [.. _steps.SelectMany(step => step.Findings)];

    /// <summary>Steps, in the order they began.</summary>
    public IReadOnlyList<UpgradeStep> Steps => [.. _steps.Select(step => step.Snapshot())];

    /// <summary>The caller keeps the handle for the step it started.</summary>
    internal StepState BeginStep(string name, string? ruleId = null)
    {
        var step = new StepState(name, ruleId);
        _steps.Add(step);
        return step;
    }

    /// <summary>The mutable backing of one step.</summary>
    internal sealed class StepState(string name, string? ruleId)
    {
        internal string Name { get; } = name;
        internal string? RuleId { get; } = ruleId;

        internal List<UpgradeMessage> Messages { get; } = [];

        internal IReadOnlyList<UpgradeFinding> Findings { get; private set; } = [];

        internal bool Structured { get; private set; }

        internal IReadOnlyList<UpgradeStep> Parts { get; set; } = [];
        internal bool IsUnchanged { get; set; }

        internal UpgradeStep Snapshot() =>
            new(Name, Messages.ToImmutableArray(), Structured, RuleId)
            {
                Parts = Parts,
                IsUnchanged = IsUnchanged,
                Findings = Findings,
            };

        internal void Ok(string text) => Add(text, UpgradeMessageStatus.Ok);

        internal void Skip(string text) => Add(text, UpgradeMessageStatus.Skip);

        internal void Warning(string text) => Add(text, UpgradeMessageStatus.Warning);

        internal void Add(string text, UpgradeMessageStatus status)
        {
            Messages.Add(new UpgradeMessage(text, status));
            // A later message (for instance a failure) still needs the legacy renderer.
            Structured = false;
        }

        /// <summary>Marks this step's legacy messages as fully represented by the supplied findings.</summary>
        internal void Describe(IReadOnlyList<UpgradeFinding> findings)
        {
            Findings = [.. findings.Select(finding => finding with { RuleId = RuleId })];
            Structured = findings.Count > 0;
        }
    }
}
