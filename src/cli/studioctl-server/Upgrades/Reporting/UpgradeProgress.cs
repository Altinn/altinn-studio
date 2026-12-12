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
);

/// <summary>
/// All activity in one run is sequential, including publications by the host. No progress
/// needs to be retained by the runner. The plan and the host receipts stand on their own.
/// </summary>
internal sealed class UpgradeTrace(Action<UpgradeProgress>? observe = null)
{
    private int _sequence;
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
    internal void Omit(
        UpgradePhase phase,
        UpgradeOperation operation,
        UpgradeActivityState state,
        string? ruleId = null,
        ValueList<string> blockedBy = default
    )
    {
        if (state is not (UpgradeActivityState.Skipped or UpgradeActivityState.Blocked or UpgradeActivityState.NotRun))
            throw new ArgumentOutOfRangeException(nameof(state));
        Publish(phase, operation, state, ruleId, blockedBy);
    }

    private void Publish(
        UpgradePhase phase,
        UpgradeOperation operation,
        UpgradeActivityState state,
        string? ruleId,
        ValueList<string> blockedBy = default
    ) => observe?.Invoke(new UpgradeProgress(RunId, ++_sequence, phase, operation, ruleId, state, blockedBy));

    internal sealed class Activity(
        UpgradeTrace trace,
        UpgradePhase phase,
        UpgradeOperation operation,
        string? ruleId,
        CancellationToken token
    ) : IDisposable
    {
        private bool _finished;

        internal void End(
            UpgradeActivityState state = UpgradeActivityState.Completed,
            ValueList<string> blockedBy = default
        )
        {
            if (_finished || state == UpgradeActivityState.Started)
                throw new InvalidOperationException("An activity must have exactly one terminal state.");
            _finished = true;
            trace.Publish(phase, operation, state, ruleId, blockedBy);
        }

        public void Dispose()
        {
            if (!_finished)
                End(token.IsCancellationRequested ? UpgradeActivityState.Cancelled : UpgradeActivityState.Failed);
        }
    }
}
