using System.Collections.Immutable;
using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Keep receipts and decisions independent of the text returned to the current CLI.</summary>
internal sealed record UpgradeSummary(
    UpgradeTarget Target,
    UpgradeOutcome Outcome,
    UpgradeAssessment? Assessment,
    IReadOnlyList<UpgradeReceipt> Changes,
    IReadOnlyList<UpgradeCheck> Checks,
    IReadOnlyList<UpgradeProgress> Operations
)
{
    public UpgradeFinding? Problem { get; init; }
    public UpgradeFinding? Staging { get; init; }
    public IReadOnlyList<UpgradeFinding> Findings => Assessment?.Findings ?? [];
}

internal sealed record GitDiagnostic(string Diagnostic) : UpgradeDetail;

/// <summary>Records host actions separately from the immutable proposal supplied by the engine.</summary>
internal sealed record UpgradeReceipt(UpgradeChange Proposal, bool Applied, bool Staged)
{
    public string Path => Proposal.Path;
}

/// <summary>One run owns its observer and receipts, including partial application on failure.</summary>
internal sealed class UpgradeRun(UpgradeTarget target, Action<UpgradeProgress>? progress)
{
    private UpgradePlan? _plan;
    private readonly HashSet<string> _applied = new(StringComparer.Ordinal);
    private readonly HashSet<string> _staged = new(StringComparer.Ordinal);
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
        _applied.UnionWith(plan.AppliedPaths);
    }

    public UpgradeFinding Stage(string projectFolder, CancellationToken token)
    {
        const string id = "git.staging";
        using var activity = Trace.Start(UpgradePhase.Finish, UpgradeOperation.Stage, token, id);
        token.ThrowIfCancellationRequested();
        var assessment = _plan?.Assessment ?? throw new InvalidOperationException("Stage requires an applied plan.");
        var staging = GitOperations.StageChanges(
            projectFolder,
            assessment.Changes.Where(change => _applied.Contains(change.Path)),
            path => _staged.Add(path),
            token
        );
        _staging = new UpgradeStep(id, new MigrationResult([staging]));
        activity.End(_staging.State, step: _staging);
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
        if ((failure ?? _plan?.Assessment.Problem) is { } problem)
        {
            var diagnostic = UpgradePresentation.Problem(problem);
            error += (_plan?.Paths?.Local(diagnostic) ?? diagnostic) + Environment.NewLine;
        }
        IReadOnlyList<UpgradeStep> steps = _plan?.Assessment.Steps ?? [];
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
        if (_plan?.Assessment.MigrationBlocked == true)
            message = "Upgrade stopped before application";
        return new AppUpgradeResult(true, code, message, output, error, steps)
        {
            Paths = _plan?.Paths,
            Summary = Summary(outcome, failureCheck) with
            {
                Problem = failure ?? _plan?.Assessment.Problem,
                Staging = _staging?.Findings.Single(),
            },
        };
    }

    private UpgradeSummary Summary(UpgradeOutcome outcome, UpgradeCheck? failureCheck = null)
    {
        var assessment = _plan?.Assessment;
        var checks = assessment?.Checks ?? new UpgradeReport().Checks.ToImmutableArray();
        var changes = assessment?.Changes ?? [];
        return new(
            target,
            outcome,
            assessment,
            changes.Select(Receipt).ToImmutableArray(),
            failureCheck is null ? checks : checks.Append(failureCheck).ToImmutableArray(),
            Trace.Outcomes.ToImmutableArray()
        );
    }

    private UpgradeReceipt Receipt(UpgradeChange change) =>
        new(change, _applied.Contains(change.Path), _staged.Contains(change.Path));
}
