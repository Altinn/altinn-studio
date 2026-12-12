namespace Altinn.Studio.AppUpgrade;

internal enum MigrationStatus
{
    Completed,
    Manual,
    Failed,
}

/// <summary>
/// Runs rules in their declared order. A missing prerequisite blocks dependent rules while
/// independent checks remain available. An unexpected failure invalidates the working copy itself.
/// </summary>
internal sealed class MigrationPipeline(
    string root,
    ChangeJournal? journal,
    UpgradeReport report,
    CancellationToken cancellationToken
)
{
    private readonly AppFiles _files = new(root);
    private readonly Dictionary<string, MigrationStatus> _executed = new(StringComparer.Ordinal);
    private bool _stopped;

    public MigrationStatus Status { get; private set; }

    public async Task Run(IEnumerable<Migration> migrations)
    {
        var rules = migrations.ToArray();
        Validate(rules);
        foreach (var rule in rules)
        {
            if (_stopped)
                break;

            cancellationToken.ThrowIfCancellationRequested();
            var blocker = BlockedBy(rule.Prerequisite);
            if (blocker is not null)
            {
                report.Block(rule.Id, blocker);
                if (rule.RequiredForApplication)
                    report.Withhold(blocker);
                if (rule.AnalyzeIfBlocked is null)
                    continue;
            }
            await Execute(rule, blocker is not null);
        }
    }

    public async Task<MigrationStatus> Run(Migration migration)
    {
        await Run([migration]);
        return report.Blocked.ContainsKey(migration.Id) ? Status : _executed.GetValueOrDefault(migration.Id, Status);
    }

    internal UpgradeCheck Check(string name, Migration rule)
    {
        if (report.Blocked.TryGetValue(rule.Id, out var blocker))
            return new UpgradeCheck(name, "blocked") { BlockedBy = blocker };
        if (!_executed.TryGetValue(rule.Id, out var result))
            return new UpgradeCheck(name, "not run");
        return new UpgradeCheck(name, result == MigrationStatus.Completed ? "passed" : "failed");
    }

    private string? BlockedBy(string? prerequisite)
    {
        if (prerequisite is null)
            return null;
        if (report.Blocked.TryGetValue(prerequisite, out var blocker))
            return blocker;
        return _executed[prerequisite] == MigrationStatus.Completed ? null : prerequisite;
    }

    private void Validate(Migration[] rules)
    {
        var registered = new HashSet<string>(_executed.Keys, StringComparer.Ordinal);
        registered.UnionWith(report.Blocked.Keys);
        foreach (var rule in rules)
        {
            if (rule.Prerequisite is { } prerequisite && !registered.Contains(prerequisite))
                throw new InvalidOperationException($"Migration '{rule.Id}' requires '{prerequisite}' to run first.");
            if (!registered.Add(rule.Id))
                throw new InvalidOperationException($"Duplicate migration id '{rule.Id}'.");
        }
    }

    private async Task Execute(Migration rule, bool blocked)
    {
        var step = report.BeginStep(rule.Name, rule.Id);
        var context = new MigrationContext(_files, journal?.For(rule.Id) ?? default, cancellationToken);
        MigrationResult result;
        try
        {
            if (blocked && rule.AnalyzeIfBlocked is { } inspect)
            {
                var findings = await inspect(_files, cancellationToken);
                if (findings.Any(finding => finding.Disposition == UpgradeDisposition.Verified))
                    throw new InvalidOperationException(
                        $"The read-only check for '{rule.Id}' claimed a verified edit."
                    );
                result = new MigrationResult { Findings = findings };
            }
            else
                result = await rule.Execute(context);
            cancellationToken.ThrowIfCancellationRequested();
            if (
                result.CanContinueAfterFailure
                || (rule.RequiredForApplication && result.Status == MigrationStatus.Manual)
            )
            {
                if (journal is not null)
                    UpgradeWorkspace.VerifyRecovery(root, journal, rule.Id, cancellationToken);
                report.Withhold(rule.Id);
            }
            else if (result.Status != MigrationStatus.Failed && result.Edits.Count != 0)
                context.Edits.Apply(result.Edits);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            result = new MigrationResult([new(FileAccessDiagnostics.Describe(exception), UpgradeMessageStatus.Failed)]);
        }

        Record(rule, step, result);
    }

    private void Record(Migration rule, UpgradeReport.StepState step, MigrationResult result)
    {
        foreach (var message in result.Messages)
            step.Add(message.Text, message.Status);
        if (result.Findings.Count != 0)
            step.Describe(result.Findings);
        else if (result.Messages.Count == 0 && result.Edits.Count > 0)
            step.Ok($"Updated {result.Edits.Count} file(s)");
        else if (result.Messages.Count == 0)
            step.Add(rule.Unchanged, rule.CleanStatus);

        var status = result.Status;
        _executed.Add(rule.Id, status);
        if (status == MigrationStatus.Failed)
        {
            if (rule.FailureGuidance is { } guidance)
                step.Add(guidance, UpgradeMessageStatus.Todo);
            _stopped = !result.CanContinueAfterFailure;
        }
        if (Status != MigrationStatus.Failed && status != MigrationStatus.Completed)
            Status = status;
    }
}
