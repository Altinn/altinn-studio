using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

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

    public MigrationStatus Status { get; private set; }

    public async Task Run(IEnumerable<Migration> migrations)
    {
        var rules = migrations.ToArray();
        Validate(rules);
        foreach (var rule in rules)
        {
            if (Status == MigrationStatus.Failed)
            {
                report.Trace.Omit(UpgradePhase.Plan, UpgradeOperation.RunRule, UpgradeActivityState.NotRun, rule.Id);
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var blockers = Blockers(rule);
            if (blockers.IsEmpty)
            {
                await Execute(rule, null);
                continue;
            }

            report.Block(rule.Id, blockers);
            if (rule.RequiredForApplication)
                foreach (var blocker in blockers)
                    report.Withhold(blocker);
            if (rule.AnalyzeIfBlocked is { } inspect)
                await Execute(rule, inspect);
            else
                report.Trace.Omit(
                    UpgradePhase.Plan,
                    UpgradeOperation.RunRule,
                    UpgradeActivityState.Blocked,
                    rule.Id,
                    [.. blockers]
                );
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

    private ImmutableArray<string> Blockers(Migration rule)
    {
        if (rule.Prerequisites.IsEmpty)
            return [];

        // A read-only inspection may have succeeded while the edit remained blocked.
        // Propagate the original causes once even if several paths lead to the same rule.
        return [.. rule.Prerequisites.SelectMany(Causes).Distinct(StringComparer.Ordinal)];

        IEnumerable<string> Causes(string prerequisite)
        {
            if (report.Blocked.TryGetValue(prerequisite, out var causes))
                return causes;
            return _executed[prerequisite] == MigrationStatus.Completed ? [] : [prerequisite];
        }
    }

    private void Validate(Migration[] rules)
    {
        var registered = new HashSet<string>(_executed.Keys, StringComparer.Ordinal);
        registered.UnionWith(report.Blocked.Keys);
        foreach (var rule in rules)
        {
            foreach (var prerequisite in rule.Prerequisites)
            {
                if (!registered.Contains(prerequisite))
                    throw new InvalidOperationException(
                        $"Migration '{rule.Id}' requires '{prerequisite}' to run first."
                    );
            }
            if (!registered.Add(rule.Id))
                throw new InvalidOperationException($"Duplicate migration id '{rule.Id}'.");
        }
    }

    private async Task Execute(Migration rule, InspectSource? inspect)
    {
        using var activity = report.Trace.Start(
            UpgradePhase.Plan,
            UpgradeOperation.RunRule,
            cancellationToken,
            rule.Id
        );
        var step = report.BeginStep(rule.Name, rule.Id);
        var writer = journal?.For(rule.Id) ?? default;
        var pending = new PendingEdits();
        var context = new MigrationContext(
            _files,
            rule.Kind == MigrationKind.Tool ? writer : pending.Collector,
            cancellationToken
        );
        MigrationResult result;
        try
        {
            if (inspect is not null)
            {
                result = new MigrationResult(findings: await inspect(_files, cancellationToken));
            }
            else
                result = await rule.Execute(context);
            cancellationToken.ThrowIfCancellationRequested();
            if (
                (inspect is not null || rule.Kind == MigrationKind.SourceCheck)
                && (result.Edits.Count > 0 || result.Findings.Any(f => f.Disposition == UpgradeDisposition.Verified))
            )
                throw new InvalidOperationException($"The read-only check for '{rule.Id}' claimed a verified edit.");
            if (
                result.Status == MigrationStatus.Unavailable
                || (rule.RequiredForApplication && result.Status == MigrationStatus.Manual)
            )
            {
                if (journal is not null)
                    UpgradeWorkspace.VerifyRecovery(root, journal, rule.Id, cancellationToken);
                report.Withhold(rule.Id);
            }
            else if (result.Status != MigrationStatus.Failed)
            {
                result = pending.Complete(result);
                if (result.Edits.Count > 0)
                    writer.Apply(result.Edits);
                pending.RetireDirectories(root, writer, result.RetireIfEmpty);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            result = new MigrationResult([new(FileAccessDiagnostics.Describe(exception), UpgradeMessageStatus.Failed)]);
        }

        Record(rule, step, result);
        if (inspect is not null && !result.Findings.Any(f => f.IsFailure))
            activity.End(UpgradeActivityState.Blocked, [.. report.Blocked[rule.Id]]);
        else
            activity.End(
                result.Status switch
                {
                    MigrationStatus.Failed => UpgradeActivityState.Failed,
                    MigrationStatus.Unavailable => UpgradeActivityState.Unavailable,
                    MigrationStatus.Manual => UpgradeActivityState.Manual,
                    _ when step.IsUnchanged => UpgradeActivityState.Skipped,
                    _ => UpgradeActivityState.Completed,
                }
            );
    }

    private void Record(Migration rule, UpgradeReport.StepState step, MigrationResult result)
    {
        step.Parts = result.Parts;
        foreach (var message in result.LegacyMessages)
            step.Add(message.Text, message.Status);
        if (result.Findings.Count != 0)
            step.Describe(result.Findings);
        else if (
            result.LegacyMessages.Count == 0
            && result.Edits.Count > 0
            && rule.CleanStatus != UpgradeMessageStatus.Ok
        )
            step.Ok($"Updated {result.Edits.Count} file(s)");
        else if (result.LegacyMessages.Count == 0)
        {
            step.IsUnchanged = result.Edits.Count == 0;
            step.Add(rule.Unchanged, rule.CleanStatus);
        }

        var status = result.Status;
        _executed.Add(rule.Id, status);
        if (status is MigrationStatus.Failed or MigrationStatus.Unavailable && rule.FailureGuidance is { } guidance)
            step.Add(guidance, UpgradeMessageStatus.Todo);

        // A later clean or manual step never hides an earlier failure.
        Status = (Status, status) switch
        {
            (_, MigrationStatus.Failed) => MigrationStatus.Failed,
            (MigrationStatus.Unavailable, _) => MigrationStatus.Unavailable,
            (_, MigrationStatus.Completed) => Status,
            _ => status,
        };
    }
}
