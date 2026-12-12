using Altinn.Studio.StudioctlServer.Platform;
using Altinn.Studio.StudioctlServer.Upgrades;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Persistable results exclude raw child process output, settings values and source contents.</summary>
internal sealed record UpgradeSummary(
    int SchemaVersion,
    string EngineVersion,
    string RunId,
    string Mode,
    string Kind,
    string SourceDigest,
    string CandidateDigest,
    string Target,
    string Outcome,
    IReadOnlyList<UpgradeReceipt> Changes,
    IReadOnlyList<UpgradeFinding> Findings,
    IReadOnlyDictionary<string, string> EvidenceHashes,
    IReadOnlyList<UpgradeCheck> Checks
);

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

/// <summary>One run owns its identity, observer and receipts, including partial application on failure.</summary>
internal sealed class UpgradeRun(string kind, bool preview, Action<UpgradeProgress>? progress = null)
{
    private UpgradePlan? _plan;
    private UpgradeReceipt[] _receipts = [];
    private UpgradeStep? _staging;
    public bool Preview { get; } = preview;
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public void Activity(UpgradeProgress activity) => progress?.Invoke(activity);

    // Keep the original diagnostic on the local response. A stream consumer can act on
    // the check code without learning checkout paths, Git errors or SDK output.
    public AppUpgradeResult Refuse(string code, string message) =>
        AppUpgradeResult.Invalid(message) with
        {
            Summary = Summary("failed", new UpgradeCheck("preflight", "failed") { Code = code }),
        };

    public void Record(UpgradePlan plan)
    {
        _plan = plan;
        var applied = plan.AppliedPaths.ToHashSet(StringComparer.Ordinal);
        _receipts = [.. plan.Changes.Select(c => new UpgradeReceipt(c, applied.Contains(c.Path)))];
    }

    public void Stage(string projectFolder)
    {
        const string name = "Staging changes";
        Activity(new("Finish", name));
        _staging = new UpgradeStep(name, []);
        if (GitOperations.StageChanges(projectFolder, _receipts) is { } message)
            _staging = new UpgradeStep(name, [message]);
    }

    public AppUpgradeResult Finish(UpgradeOutcome outcome, string? failure = null, UpgradeCheck? failureCheck = null)
    {
        var (code, message, status) = outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed", "completed"),
            UpgradeOutcome.Manual => (3, "manual follow-up required", "manual"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed", "unsupported"),
            _ => (1, "upgrade failed", "failed"),
        };
        var output = _plan?.Output ?? "";
        var error = _plan?.Error ?? "";
        if (failure is not null)
            error += failure + Environment.NewLine;
        IReadOnlyList<UpgradeStep> steps = _plan?.Steps ?? [];
        if (_staging is not null)
        {
            if (steps.Count > 0)
                steps = [.. steps, _staging];
            else
            {
                output += _staging.Name + Environment.NewLine;
                output += string.Concat(_staging.Messages.Select(entry => entry.Text + Environment.NewLine));
            }
        }
        if (_plan is { MigrationBlocked: true })
            message = "Upgrade stopped before application";
        return new AppUpgradeResult(true, code, message, output, error, steps)
        {
            Summary = Summary(status, failureCheck),
        };
    }

    public UpgradeSummary Summary(string outcome, UpgradeCheck? failureCheck = null)
    {
        var checks = _plan?.Checks ?? [new("analysis", "not run"), new("restore", "not run"), new("build", "not run")];
        return new(
            1,
            StudioctlUserAgent.Version,
            Id,
            Preview ? "preview" : "apply",
            kind,
            _plan?.SourceDigest ?? "",
            _plan?.CandidateDigest ?? "",
            _plan?.TargetVersion ?? kind,
            outcome,
            _receipts,
            _plan?.Findings ?? [],
            _plan?.EvidenceHashes ?? new Dictionary<string, string>(),
            failureCheck is null ? checks : [.. checks, failureCheck]
        );
    }
}
