using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade;

internal enum UpgradePhase
{
    Inspect,
    Analyze,
    Plan,
    Verify,
    Apply,
    Finish,
}

internal enum UpgradeOperation
{
    WaitForService,
    CheckCheckout,
    CheckSdk,
    Copy,
    CompileSource,
    RunRule,
    Verify,
    Apply,
    Stage,
}

internal enum UpgradeActivityState
{
    Started,
    Completed,
    Manual,
    Skipped,
    Blocked,
    Unavailable,
    Failed,
    Cancelled,
    NotRun,
}

/// <summary>
/// One local observation. The phase groups related operations. A rule has the same identity
/// here, in the final decisions and in the owners of each changed file.
/// </summary>
internal sealed record UpgradeProgress(
    Guid RunId,
    int Sequence,
    UpgradePhase Phase,
    UpgradeOperation Operation,
    string? RuleId,
    UpgradeActivityState State,
    ValueList<string> BlockedBy
)
{
    /// <summary>
    /// Available when an operation produced a result. The same immutable decisions go to the final
    /// report. Keep them local because evidence and diagnostics can include application data.
    /// </summary>
    internal UpgradeStep? Step { get; init; }
}

/// <summary>
/// Activity in one run is sequential. Keep one terminal observation per operation, even with
/// no subscriber. Starting an operation is transient. Omitted work remains visible in the result.
/// </summary>
internal sealed class UpgradeTrace(Action<UpgradeProgress>? observe = null)
{
    private int _sequence;
    private readonly List<UpgradeProgress> _outcomes = [];

    internal IReadOnlyList<UpgradeProgress> Outcomes => _outcomes.AsReadOnly();
    internal Guid RunId { get; } = Guid.NewGuid();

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
        var observation = new UpgradeProgress(RunId, ++_sequence, phase, operation, ruleId, state, blockedBy)
        {
            Step = step,
        };
        if (state != UpgradeActivityState.Started)
            _outcomes.Add(observation);
        observe?.Invoke(observation);
        return observation;
    }

    internal sealed class Activity(
        UpgradeTrace trace,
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
            return trace.Publish(phase, operation, state, ruleId, blockedBy, step);
        }

        public void Dispose()
        {
            if (!_finished)
                End(token.IsCancellationRequested ? UpgradeActivityState.Cancelled : UpgradeActivityState.Failed);
        }
    }
}
