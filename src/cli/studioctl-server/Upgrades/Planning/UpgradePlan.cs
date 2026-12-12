using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Which checkout files must still match the inputs used for planning.</summary>
internal enum UpgradeValidation
{
    /// <summary>Recheck the full source snapshot, including files consulted but left untouched.</summary>
    SourceSnapshot,

    /// <summary>Only guard write destinations when applying immediately in a managed checkout.</summary>
    Destinations,
}

/// <summary>
/// An inspectable proposal bound to the checkout it came from. The private working copy and the
/// verification manifest stay inside this object. Disposing an unapplied plan discards all edits.
/// </summary>
internal sealed class UpgradePlan : IDisposable
{
    private readonly Lock _gate = new();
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
        Assessment = new UpgradeAssessment(outcome, report, workspace?.Source, candidate);
        Paths = workspace?.Paths;
        string Local(string text) => Paths?.Local(text) ?? text;
        Output = Local(output);
        Error = Local(error);
    }

    public UpgradeAssessment Assessment { get; }
    internal CheckoutPaths? Paths { get; }

    /// <summary>Free-form diagnostics for interactive use. They may contain application data.</summary>
    public string Output { get; }
    public string Error { get; }

    public bool CanApply
    {
        get
        {
            lock (_gate)
                return _pending.HasValue;
        }
    }

    /// <summary>
    /// Snapshot of successful writes and deletions, in order. Available even after an observer
    /// throws, publication fails, the operation is cancelled or this plan is disposed.
    /// </summary>
    public IReadOnlyList<string> AppliedPaths
    {
        get
        {
            lock (_gate)
                return _applied.ToImmutableArray();
        }
    }

    /// <summary>Revalidate the entire checkout snapshot before publishing a retained proposal.</summary>
    public void Apply(Action<string>? applied = null, CancellationToken cancellationToken = default) =>
        Apply(UpgradeValidation.SourceSnapshot, applied, cancellationToken);

    /// <summary>
    /// A plan can be applied once. Each repository-relative path is recorded before the callback
    /// runs. An exception (including one from the callback) stops further writes without rolling
    /// back completed changes. Plan again against the new source before retrying.
    /// </summary>
    public void Apply(
        UpgradeValidation validation,
        Action<string>? applied = null,
        CancellationToken cancellationToken = default
    )
    {
        if (!Enum.IsDefined(validation))
            throw new ArgumentOutOfRangeException(nameof(validation));

        UpgradeWorkspace workspace;
        UpgradeCandidate candidate;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pending is not { } pending)
                throw new InvalidOperationException("No pending upgrade proposal. Create a new plan before applying.");
            cancellationToken.ThrowIfCancellationRequested();
            (workspace, candidate) = pending;
            _pending = null;
        }

        // Apply now owns the workspace. A concurrent or reentrant Dispose cannot delete it,
        // and callbacks can read the receipt without waiting for other observers to return.
        using (workspace)
        {
            if (validation == UpgradeValidation.SourceSnapshot)
                workspace.EnsureSourceUnchanged(cancellationToken);
            workspace.Apply(candidate, cancellationToken, Record);
        }

        void Record(string path)
        {
            lock (_gate)
                _applied.Add(path);
            applied?.Invoke(path);
        }
    }

    /// <summary>Discard an unclaimed proposal. An application already in progress owns its workspace.</summary>
    public void Dispose()
    {
        UpgradeWorkspace? workspace;
        lock (_gate)
        {
            _disposed = true;
            workspace = _pending?.Workspace;
            _pending = null;
        }
        workspace?.Dispose();
    }
}
