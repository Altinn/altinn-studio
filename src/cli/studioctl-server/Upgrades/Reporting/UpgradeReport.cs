using System.Collections.Immutable;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Records one run. Starts are transient. Each terminal observation is retained even without
/// a subscriber. Planning and publication take separate snapshots of the same observations.
/// </summary>
internal sealed class UpgradeReport(Action<UpgradeProgress>? observe = null)
{
    private readonly Guid _runId = Guid.NewGuid();
    private readonly List<UpgradeProgress> _outcomes = [];
    private int _sequence;
    private readonly HashSet<string> _applicationBlockers = new(StringComparer.Ordinal);

    internal IReadOnlyList<UpgradeProgress> Operations => _outcomes.ToImmutableArray();
    internal UpgradeFinding? Problem { get; set; }
    public bool CanApply => _applicationBlockers.Count == 0;

    internal void Withhold(string rule) => _applicationBlockers.Add(rule);

    public IEnumerable<UpgradeFinding> Findings => Steps.SelectMany(step => step.Findings);

    public IReadOnlyList<UpgradeStep> Steps =>
        _outcomes.Select(operation => operation.Step).OfType<UpgradeStep>().ToImmutableArray();

    internal Activity Start(
        UpgradePhase phase,
        UpgradeOperation operation,
        CancellationToken token,
        string? ruleId = null
    )
    {
        Publish(phase, operation, UpgradeActivityState.Started, ruleId);
        return new Activity(this, phase, operation, ruleId, token);
    }

    /// <summary>An operation that never started has just one observation.</summary>
    internal UpgradeProgress Omit(
        UpgradePhase phase,
        UpgradeOperation operation,
        UpgradeActivityState state,
        string? ruleId = null,
        ValueList<string> blockedBy = default
    )
    {
        if (state is not (UpgradeActivityState.Skipped or UpgradeActivityState.Blocked or UpgradeActivityState.NotRun))
            throw new ArgumentOutOfRangeException(nameof(state));
        return Publish(phase, operation, state, ruleId, blockedBy);
    }

    private UpgradeProgress Publish(
        UpgradePhase phase,
        UpgradeOperation operation,
        UpgradeActivityState state,
        string? ruleId,
        ValueList<string> blockedBy = default,
        UpgradeStep? step = null
    )
    {
        var observation = new UpgradeProgress(_runId, ++_sequence, phase, operation, ruleId, state, blockedBy)
        {
            Step = step,
        };
        if (state != UpgradeActivityState.Started)
            _outcomes.Add(observation);
        observe?.Invoke(observation);
        return observation;
    }

    internal sealed class Activity(
        UpgradeReport report,
        UpgradePhase phase,
        UpgradeOperation operation,
        string? ruleId,
        CancellationToken token
    ) : IDisposable
    {
        private bool _finished;

        internal UpgradeProgress End(
            UpgradeActivityState state = UpgradeActivityState.Completed,
            ValueList<string> blockedBy = default,
            UpgradeStep? step = null
        )
        {
            if (_finished || state == UpgradeActivityState.Started)
                throw new InvalidOperationException("An activity must have exactly one terminal state.");
            if (step is not null && ruleId != step.RuleId)
                throw new InvalidOperationException("An activity cannot publish another rule's result.");
            _finished = true;
            return report.Publish(phase, operation, state, ruleId, blockedBy, step);
        }

        public void Dispose()
        {
            if (!_finished)
                End(token.IsCancellationRequested ? UpgradeActivityState.Cancelled : UpgradeActivityState.Failed);
        }
    }
}
