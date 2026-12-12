using System.Collections.Immutable;
using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Keep receipts and decisions independent of the text returned to the current CLI.</summary>
internal sealed record UpgradeSummary(
    string Kind,
    string SourceDigest,
    string CandidateDigest,
    string Target,
    UpgradeOutcome Outcome,
    IReadOnlyList<UpgradeReceipt> Changes,
    IReadOnlyList<UpgradeFinding> Findings,
    IReadOnlyDictionary<string, string> EvidenceHashes,
    IReadOnlyList<UpgradeCheck> Checks,
    UpgradeLibrary Library,
    IReadOnlyList<UpgradeProgress> Operations
)
{
    public UpgradeFinding? Problem { get; init; }
    public UpgradeFinding? Staging { get; init; }
}

internal sealed record GitDiagnostic(string Diagnostic) : UpgradeDetail;

/// <summary>Records host actions separately from the immutable proposal supplied by the engine.</summary>
internal sealed class UpgradeReceipt(UpgradeChange change, bool applied)
{
    internal UpgradeChange Proposal { get; } = change;
    public string Path => Proposal.Path;
    public string? BeforeHash => Proposal.BeforeHash;
    public string? AfterHash => Proposal.AfterHash;
    public string Operation => Proposal.Operation;
    public IReadOnlyList<string> Owners => Proposal.Owners;
    public bool Applied { get; } = applied;
    public bool Staged { get; set; }
}

/// <summary>One run owns its observer and receipts, including partial application on failure.</summary>
internal sealed class UpgradeRun(string kind, Action<UpgradeProgress>? progress)
{
    private UpgradePlan? _plan;
    private UpgradeReceipt[] _receipts = [];
    private UpgradeStep? _staging;

    public UpgradeTrace Trace { get; } = new(progress);

    public AppUpgradeResult Refuse(UpgradeFinding problem) =>
        AppUpgradeResult.Invalid(UpgradePresentation.Problem(problem)) with
        {
            Summary = Summary(
                UpgradeOutcome.Refused,
                new UpgradeCheck("preflight", UpgradeCheckStatus.Failed) { Code = problem.Code }
            ) with
            {
                Problem = problem,
            },
        };

    public void Record(UpgradePlan plan)
    {
        _plan = plan;
        var applied = plan.AppliedPaths.ToHashSet(StringComparer.Ordinal);
        _receipts = [.. plan.Changes.Select(c => new UpgradeReceipt(c, applied.Contains(c.Path)))];
    }

    public UpgradeFinding Stage(string projectFolder, CancellationToken token)
    {
        const string id = "git.staging";
        using var activity = Trace.Start(UpgradePhase.Finish, UpgradeOperation.Stage, token, id);
        token.ThrowIfCancellationRequested();
        var staging = GitOperations.StageChanges(projectFolder, _receipts, token);
        _staging = new UpgradeStep(id, new MigrationResult([staging]));
        activity.End(
            staging.Disposition switch
            {
                UpgradeDisposition.Failed => UpgradeActivityState.Failed,
                UpgradeDisposition.Unchanged => UpgradeActivityState.Skipped,
                _ => UpgradeActivityState.Completed,
            },
            step: _staging
        );
        return _staging.Findings.Single();
    }

    public AppUpgradeResult Finish(
        UpgradeOutcome outcome,
        UpgradeFinding? failure = null,
        UpgradeCheck? failureCheck = null
    )
    {
        var (code, message) = outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed"),
            UpgradeOutcome.Manual => (3, "upgrade completed"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };
        var output = _plan?.Output ?? "";
        var error = _plan?.Error ?? "";
        if ((failure ?? _plan?.Problem) is { } problem)
        {
            var diagnostic = UpgradePresentation.Problem(problem);
            error += (_plan?.Paths?.Local(diagnostic) ?? diagnostic) + Environment.NewLine;
        }
        IReadOnlyList<UpgradeStep> steps = _plan?.Steps ?? [];
        if (_staging is { Findings: [{ IsFailure: false } staging] })
        {
            if (steps.Count > 0)
                steps = [.. steps, _staging];
            else
            {
                // The older frontend and backend commands return a flat transcript.
                output += "Staging changes" + Environment.NewLine;
                output += string.Concat(
                    UpgradePresentation.Messages(staging).Select(entry => entry.Text + Environment.NewLine)
                );
            }
        }
        if (_plan is { MigrationBlocked: true })
            message = "Upgrade stopped before application";
        return new AppUpgradeResult(true, code, message, output, error, steps)
        {
            Paths = _plan?.Paths,
            Summary = Summary(outcome, failureCheck) with
            {
                Problem = failure ?? _plan?.Problem,
                Staging = _staging?.Findings.Single(),
            },
        };
    }

    private UpgradeSummary Summary(UpgradeOutcome outcome, UpgradeCheck? failureCheck = null)
    {
        var checks =
            _plan?.Checks
            ??
            [
                new("analysis", UpgradeCheckStatus.NotRun),
                new("restore", UpgradeCheckStatus.NotRun),
                new("build", UpgradeCheckStatus.NotRun),
            ];
        return new(
            kind,
            _plan?.SourceDigest ?? "",
            _plan?.CandidateDigest ?? "",
            _plan?.TargetVersion ?? kind,
            outcome,
            _receipts,
            _plan?.Findings ?? [],
            _plan?.EvidenceHashes ?? new Dictionary<string, string>(),
            failureCheck is null ? checks : [.. checks, failureCheck],
            _plan?.Library ?? new UpgradeLibrary(),
            Trace.Outcomes.ToImmutableArray()
        );
    }
}
