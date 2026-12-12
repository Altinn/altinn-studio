using System.Globalization;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Platform;

namespace Altinn.Studio.Cli.Upgrade;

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
    IReadOnlyList<UpgradeChange> Changes,
    IReadOnlyList<UpgradeFinding> Findings,
    IReadOnlyDictionary<string, string> EvidenceHashes,
    IReadOnlyList<UpgradeCheck> Checks
);

/// <summary>One run owns its identity and observer. Only the final result is authoritative.</summary>
internal sealed class UpgradeRun
{
    private readonly string _kind;
    private readonly Action<string, string>? _progress;

    public UpgradeRun(string kind, bool preview, Action<string, string>? progress = null)
    {
        _kind = kind;
        Preview = preview;
        _progress = progress;
        Report = new UpgradeReport { StepStarted = Activity, PhaseStarted = Phase };
    }

    public void Start(UpgradeWorkspace workspace)
    {
        _sourceDigest = workspace.SourceDigest;
        _sourceFiles = workspace.SourceFiles;
        _prefix = workspace.Root + Path.DirectorySeparatorChar;
    }

    public string Relative(string message) =>
        _prefix.Length == 0 ? message : message.Replace(_prefix, "", StringComparison.Ordinal);

    private string _prefix = "";
    private string _sourceDigest = "";
    private IReadOnlyDictionary<string, string> _sourceFiles = new Dictionary<string, string>();
    public UpgradeCandidate? Candidate { get; set; }
    public UpgradeReport Report { get; }
    public StringWriter Output { get; } = new(CultureInfo.InvariantCulture);
    public StringWriter Error { get; } = new(CultureInfo.InvariantCulture);
    public bool Preview { get; }
    public string Id { get; } = Guid.NewGuid().ToString("N");
    private string _phase = "Inspect";

    public void Phase(string phase) => _phase = phase;

    public void Activity(string activity) => _progress?.Invoke(_phase, activity);

    public UpgradeSummary Finish(int exitCode)
    {
        var version = Candidate?.Description is AppDescription.FormsApp.LibraryV9OrLater v9
            ? v9.Library.Version
            : _kind;
        var outcome = exitCode switch
        {
            0 => "completed",
            2 => "unsupported",
            3 => "manual",
            _ => "failed",
        };
        List<UpgradeCheck> checks = [Report.Analysis, Report.Restore, new UpgradeCheck("build", "not run")];
        if (!Report.CanApply)
            checks.Add(new UpgradeCheck("migration", "blocked", "No candidate could be applied"));
        var findings = Findings(Report);
        var evidence = findings
            .SelectMany(finding => finding.Evidence)
            .Select(location => location.Path)
            .Distinct(StringComparer.Ordinal)
            .Where(_sourceFiles.ContainsKey)
            .ToDictionary(path => path, path => _sourceFiles[path], StringComparer.Ordinal);
        return new UpgradeSummary(
            1,
            StudioctlUserAgent.Version,
            Id,
            Preview ? "preview" : "apply",
            _kind,
            _sourceDigest,
            Candidate?.Digest ?? "",
            version,
            outcome,
            Candidate?.Changes ?? [],
            findings,
            evidence,
            checks
        );
    }

    private static List<UpgradeFinding> Findings(UpgradeReport report)
    {
        var findings = report.Findings.ToList();
        // Unconverted rules still produce arbitrary prose. Preserve their outstanding work by
        // step, keeping potentially sensitive diagnostic details only in the live response.
        foreach (var step in report.Steps.Where(s => !s.Structured))
        {
            var error = step.Messages.Any(m => m.Status == UpgradeMessageStatus.Failed);
            if (!error && !step.Messages.Any(m => m.Status == UpgradeMessageStatus.Todo))
                continue;
            var severity = error ? "error" : "manual";
            findings.Add(
                new UpgradeFinding(
                    $"legacy.{severity}",
                    "Other",
                    "review",
                    step.Name,
                    severity,
                    step.Name,
                    "See the diagnostic in the original upgrade output.",
                    []
                )
            );
        }
        return findings;
    }
}
