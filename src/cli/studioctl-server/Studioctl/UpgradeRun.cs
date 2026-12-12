using Altinn.Studio.StudioctlServer.Platform;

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
internal sealed class UpgradeReceipt(UpgradeChange change)
{
    internal UpgradeChange Proposal { get; } = change;
    public string Path => Proposal.Path;
    public string? BeforeHash => Proposal.BeforeHash;
    public string? AfterHash => Proposal.AfterHash;
    public string Operation => Proposal.Operation;
    public IReadOnlyList<string> Owners => Proposal.Owners;
    public bool Applied { get; set; }
    public bool Staged { get; set; }
}

/// <summary>One run owns its identity, observer and receipts, including partial application on failure.</summary>
internal sealed class UpgradeRun(string kind, bool preview, Action<string, string>? progress = null)
{
    private UpgradePlan? _plan;
    private Dictionary<string, UpgradeReceipt> _receipts = new(StringComparer.Ordinal);
    private UpgradeStep? _staging;
    public bool Preview { get; } = preview;
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public void Activity(string phase, string activity) => progress?.Invoke(phase, activity);

    public void Record(UpgradePlan plan)
    {
        _plan = plan;
        _receipts = plan.Changes.ToDictionary(c => c.Path, c => new UpgradeReceipt(c), StringComparer.Ordinal);
    }

    public void Applied(string path) => _receipts[path].Applied = true;

    public void Stage(string projectFolder)
    {
        const string name = "Staging changes";
        Activity("Finish", name);
        _staging = new UpgradeStep(name, []);
        if (GitOperations.StageChanges(projectFolder, _receipts.Values) is { } message)
            _staging = new UpgradeStep(name, [message]);
    }

    public AppUpgradeResult Finish(UpgradeOutcome outcome, string? failure = null)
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
        return new AppUpgradeResult(true, code, message, output, error, steps) { Summary = Summary(status) };
    }

    public UpgradeSummary Summary(string outcome) =>
        new(
            1,
            StudioctlUserAgent.Version,
            Id,
            Preview ? "preview" : "apply",
            kind,
            _plan?.SourceDigest ?? "",
            _plan?.CandidateDigest ?? "",
            _plan?.TargetVersion ?? kind,
            outcome,
            [.. _receipts.Values],
            _plan?.Findings ?? [],
            _plan?.EvidenceHashes ?? new Dictionary<string, string>(),
            _plan?.Checks ?? [new("analysis", "not run"), new("restore", "not run"), new("build", "not run")]
        );
}
