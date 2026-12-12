using System.Collections.Frozen;
using System.Collections.Immutable;
using Altinn.Studio.Common.Domain.App;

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

/// <summary>Which checkout files must still match the inputs used for planning.</summary>
public enum UpgradeValidation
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
public sealed class UpgradePlan : IDisposable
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
        Outcome = outcome;
        SourceDigest = workspace?.SourceDigest;
        CandidateDigest = candidate?.Digest;
        TargetVersion = (candidate?.Description as AppDescription.FormsApp.LibraryV9OrLater)?.Library.Version;

        // Keep the observations independent of both the mutable collector and the private write set.
        Changes = (candidate?.Changes ?? [])
            .Select(change => change with { Owners = change.Owners.ToImmutableArray() })
            .ToImmutableArray();
        var prefix = workspace?.Root + Path.DirectorySeparatorChar;
        string Relative(string text) => workspace is null ? text : text.Replace(prefix, "", StringComparison.Ordinal);
        Output = Relative(output);
        Error = Relative(error);
        Steps = report
            .Steps.Select(step =>
                step with
                {
                    Messages = step.Messages.Select(m => m with { Text = Relative(m.Text) }).ToImmutableArray(),
                }
            )
            .ToImmutableArray();
        Findings = report
            .Findings.Select(f => f with { Evidence = f.Evidence.ToImmutableArray() })
            .Concat(LegacyFindings(Steps))
            .ToImmutableArray();
        var source = workspace?.SourceFiles ?? FrozenDictionary<string, string>.Empty;
        EvidenceHashes = Findings
            .SelectMany(finding => finding.Evidence)
            .Select(location => location.Path)
            .Distinct(StringComparer.Ordinal)
            .Where(source.ContainsKey)
            .ToFrozenDictionary(path => path, path => source[path], StringComparer.Ordinal);

        List<UpgradeCheck> checks = [report.Analysis, report.Restore, new UpgradeCheck("build", "not run")];
        MigrationBlocked = !report.CanApply;
        if (MigrationBlocked)
            checks.Add(new UpgradeCheck("migration", "blocked", "No candidate could be applied"));
        Checks = checks.ToImmutableArray();
    }

    public UpgradeOutcome Outcome { get; }
    public string? SourceDigest { get; }
    public string? CandidateDigest { get; }
    public string? TargetVersion { get; }
    public IReadOnlyList<UpgradeChange> Changes { get; }
    public IReadOnlyList<UpgradeStep> Steps { get; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    public IReadOnlyDictionary<string, string> EvidenceHashes { get; }
    public IReadOnlyList<UpgradeCheck> Checks { get; }

    /// <summary>Free-form diagnostics for interactive use. They may contain application data.</summary>
    public string Output { get; }
    public string Error { get; }

    public bool MigrationBlocked { get; }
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

    // Unconverted rules still produce arbitrary prose. Retain outstanding work by step without
    // copying potentially sensitive diagnostic details into a persistable finding.
    private static IEnumerable<UpgradeFinding> LegacyFindings(IReadOnlyList<UpgradeStep> steps)
    {
        foreach (var step in steps.Where(s => !s.Structured))
        {
            var error = step.Messages.Any(m => m.Status == UpgradeMessageStatus.Failed);
            if (!error && !step.Messages.Any(m => m.Status == UpgradeMessageStatus.Todo))
                continue;
            var severity = error ? UpgradeSeverity.Error : UpgradeSeverity.Manual;
            yield return new UpgradeFinding(
                error ? "legacy.error" : "legacy.manual",
                "Other",
                "review",
                step.Name,
                severity,
                step.Name,
                "See the diagnostic in the original upgrade output.",
                []
            )
            {
                RuleId = step.RuleId,
            };
        }
    }
}
