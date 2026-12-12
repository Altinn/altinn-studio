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
/// Immutable planning decisions. This view can outlive the working directory and has no authority
/// to apply an edit. Evidence may contain application data and is for the local caller only.
/// </summary>
internal sealed class UpgradeAssessment
{
    internal UpgradeAssessment(
        UpgradeOutcome outcome,
        UpgradeReport report,
        UpgradeSnapshot? source = null,
        UpgradeCandidate? candidate = null
    )
    {
        Outcome = outcome;
        Problem = report.Problem;
        SourceDigest = source?.Digest;
        CandidateDigest = candidate?.Digest;
        Library = report.Library;
        TargetVersion = (candidate?.Description as AppDescription.FormsApp.V9)?.Library.Version;

        // Keep the observations independent of both the mutable collector and the private write set.
        Changes = (candidate?.Changes ?? [])
            .Select(change => change with { Owners = change.Owners.ToImmutableArray() })
            .ToImmutableArray();
        Operations = report.Trace.Outcomes.ToImmutableArray();
        Steps = Operations.Select(operation => operation.Step).OfType<UpgradeStep>().ToImmutableArray();
        Findings = Steps.SelectMany(step => step.Findings).ToImmutableArray();
        var files = source?.Files ?? FrozenDictionary<string, string>.Empty;
        EvidenceHashes = Findings
            .SelectMany(finding => finding.Evidence)
            .Select(location => location.Path)
            .Distinct(StringComparer.Ordinal)
            .Where(files.ContainsKey)
            .ToFrozenDictionary(path => path, path => files[path], StringComparer.Ordinal);

        MigrationBlocked = !report.CanApply;
        Checks = report.Checks.ToImmutableArray();
    }

    public bool MigrationBlocked { get; }
    public UpgradeOutcome Outcome { get; }
    public UpgradeFinding? Problem { get; }
    public string? SourceDigest { get; }
    public string? CandidateDigest { get; }

    /// <summary>The candidate project declaration, if unambiguous. Resolution is separate.</summary>
    public string? TargetVersion { get; }
    public UpgradeLibrary Library { get; }
    public IReadOnlyList<UpgradeProgress> Operations { get; }
    public IReadOnlyList<UpgradeChange> Changes { get; }
    public IReadOnlyList<UpgradeStep> Steps { get; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    public IReadOnlyDictionary<string, string> EvidenceHashes { get; }
    public IReadOnlyList<UpgradeCheck> Checks { get; }
}
