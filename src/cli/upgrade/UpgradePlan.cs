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

/// <summary>
/// An inspectable proposal bound to the checkout it came from. The private working copy and the
/// verification manifest stay inside this object. Disposing an unapplied plan discards all edits.
/// </summary>
public sealed class UpgradePlan : IDisposable
{
    private UpgradeWorkspace? _workspace;
    private UpgradeCandidate? _candidate;
    private readonly Lock _gate = new();
    private bool _attempted;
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
        _candidate = candidate;
        _workspace = candidate is null ? null : workspace;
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
    public bool CanApply => _candidate is not null && !_attempted && !_disposed;

    /// <summary>
    /// Recheck all preconditions before writing. The callback receives the repository-relative path
    /// immediately after each successful write or deletion. An interrupted application is not rolled
    /// back. Plan again against the new source before retrying.
    /// </summary>
    public void Apply(Action<string>? applied = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_workspace is null || _candidate is null)
                throw new InvalidOperationException("The upgrade did not produce a verified proposal.");
            if (_attempted)
                throw new InvalidOperationException("Application was already attempted. Create a new plan to retry.");
            cancellationToken.ThrowIfCancellationRequested();
            _attempted = true;
            _workspace.Apply(_candidate, cancellationToken, applied);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _workspace?.Dispose();
            _workspace = null;
            _candidate = null;
        }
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
            var severity = error ? "error" : "manual";
            yield return new UpgradeFinding(
                $"legacy.{severity}",
                "Other",
                "review",
                step.Name,
                severity,
                step.Name,
                "See the diagnostic in the original upgrade output.",
                []
            );
        }
    }
}
