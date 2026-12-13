using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>The result of planning. Manual work may accompany verified edits or block the entire migration.</summary>
public enum UpgradeOutcome
{
    Completed,
    Manual,
    Unsupported,
    Refused,
    Failed,
}

/// <summary>
/// An inspectable proposal bound to the checkout it came from. The private working copy and the
/// verification manifest stay inside this object. Disposing an unapplied plan discards all edits.
/// </summary>
internal sealed class UpgradePlan : IDisposable
{
    private readonly List<string> _applied = [];
    private (UpgradeWorkspace Workspace, UpgradeCandidate Candidate)? _pending;
    private bool _disposed;

    internal UpgradePlan(
        UpgradeOutcome outcome,
        UpgradeReport report,
        string output,
        string error,
        UpgradeWorkspace? workspace = null,
        UpgradeCandidate? candidate = null
    )
    {
        if (workspace is not null && candidate is not null)
            _pending = (workspace, candidate);
        Outcome = outcome;
        Problem = report.Problem;
        MigrationBlocked = !report.CanApply;
        Changes = (candidate?.Changes ?? [])
            .Select(change => change with { Owners = change.Owners.ToImmutableArray() })
            .ToImmutableArray();
        Operations = report.Operations;
        Steps = report.Steps;
        Findings = Steps.SelectMany(step => step.Findings).ToImmutableArray();
        Paths = workspace?.Paths;
        string Local(string text) => Paths?.Local(text) ?? text;
        Output = Local(output);
        Error = Local(error);
    }

    public UpgradeOutcome Outcome { get; }
    public UpgradeFinding? Problem { get; }
    public bool MigrationBlocked { get; }
    public IReadOnlyList<UpgradeProgress> Operations { get; }
    public IReadOnlyList<UpgradeChange> Changes { get; }
    public IReadOnlyList<UpgradeStep> Steps { get; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    internal CheckoutPaths? Paths { get; }

    /// <summary>Free-form diagnostics for interactive use. They may contain application data.</summary>
    public string Output { get; }
    public string Error { get; }

    public bool CanApply => _pending.HasValue;

    /// <summary>Snapshot of successful writes and deletions, in order.</summary>
    public IReadOnlyList<string> AppliedPaths => _applied.ToImmutableArray();

    /// <summary>
    /// A plan can be applied once. Validates every destination against its expected hash before writing
    /// the first file. An exception stops further writes without rolling back completed changes.
    /// </summary>
    public void Apply(Action<string>? applied = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pending is not { } pending)
            throw new InvalidOperationException("No pending upgrade proposal. Create a new plan before applying.");
        cancellationToken.ThrowIfCancellationRequested();
        _pending = null;

        using (pending.Workspace)
        {
            pending.Workspace.Apply(
                pending.Candidate,
                cancellationToken,
                path =>
                {
                    _applied.Add(path);
                    applied?.Invoke(path);
                }
            );
        }
    }

    /// <summary>Discard an unapplied proposal.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var workspace = _pending?.Workspace;
        _pending = null;
        workspace?.Dispose();
    }
}
