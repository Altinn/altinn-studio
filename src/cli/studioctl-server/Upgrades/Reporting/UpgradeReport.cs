using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Records one upgrade run. Starts are emitted live; terminal events and steps are retained
/// for final reporting even when no live subscriber is attached.
/// </summary>
internal sealed class UpgradeReport(Action<UpgradeProgress>? observe = null)
{
    private readonly List<UpgradeProgress> _events = [];
    private readonly HashSet<string> _applicationBlockers = new(StringComparer.Ordinal);

    internal IReadOnlyList<UpgradeProgress> Events => _events.ToImmutableArray();
    internal UpgradeFinding? Problem { get; set; }
    public bool CanApply => _applicationBlockers.Count == 0;

    internal void Withhold(string rule) => _applicationBlockers.Add(rule);

    public IReadOnlyList<UpgradeStep> Steps => _events.Select(ev => ev.Step).OfType<UpgradeStep>().ToImmutableArray();

    public IEnumerable<UpgradeFinding> Findings => Steps.SelectMany(step => step.Findings);

    internal Scope Start(string id, string name, CancellationToken token)
    {
        Publish(id, name, UpgradeProgressState.Started);
        return new Scope(this, id, name, token);
    }

    internal UpgradeProgress Omit(
        string id,
        string name,
        UpgradeProgressState state,
        IReadOnlyList<string>? blockedBy = null
    )
    {
        if (state is not (UpgradeProgressState.Skipped or UpgradeProgressState.Blocked))
            throw new ArgumentOutOfRangeException(nameof(state));
        return Publish(id, name, state, blockedBy: blockedBy);
    }

    private UpgradeProgress Publish(
        string id,
        string name,
        UpgradeProgressState state,
        UpgradeStep? step = null,
        IReadOnlyList<string>? blockedBy = null
    )
    {
        var ev = new UpgradeProgress(
            id,
            name,
            state,
            step,
            blockedBy is { Count: > 0 } ? blockedBy.ToImmutableArray() : null
        );
        if (state != UpgradeProgressState.Started)
            _events.Add(ev);
        observe?.Invoke(ev);
        return ev;
    }

    internal sealed class Scope(UpgradeReport report, string id, string name, CancellationToken token) : IDisposable
    {
        private bool _finished;

        internal UpgradeProgress End(
            UpgradeProgressState state = UpgradeProgressState.Completed,
            UpgradeStep? step = null,
            IReadOnlyList<string>? blockedBy = null
        )
        {
            if (_finished || state == UpgradeProgressState.Started)
                throw new InvalidOperationException("A progress scope must have exactly one terminal state.");
            if (step is not null && id != step.RuleId)
                throw new InvalidOperationException("A progress scope cannot publish another rule's result.");
            _finished = true;
            return report.Publish(id, name, state, step, blockedBy);
        }

        public void Dispose()
        {
            if (!_finished)
                End(token.IsCancellationRequested ? UpgradeProgressState.Cancelled : UpgradeProgressState.Failed);
        }
    }
}
