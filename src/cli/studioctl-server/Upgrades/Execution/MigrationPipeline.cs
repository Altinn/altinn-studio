using Altinn.Studio.Common.Domain;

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
    private readonly Dictionary<string, UpgradeProgress> _rules = new(StringComparer.Ordinal);

    public MigrationStatus Status { get; private set; }

    public async Task Run(IEnumerable<Migration> migrations)
    {
        var rules = migrations.ToArray();
        Validate(rules);
        foreach (var rule in rules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _rules.Add(rule.Id, await RunRule(rule));
        }
    }

    public Task Run(Migration migration) => Run([migration]);

    private async Task<UpgradeProgress> RunRule(Migration rule)
    {
        if (Status == MigrationStatus.Failed)
            return report.Trace.Omit(UpgradePhase.Plan, UpgradeOperation.RunRule, UpgradeActivityState.NotRun, rule.Id);

        var blockers = Blockers(rule);
        if (blockers.Count == 0)
            return await Execute(rule, blockers);

        if (rule.RequiredForApplication)
            foreach (var blocker in blockers)
                report.Withhold(blocker);
        return rule.AnalyzeIfBlocked is not null
            ? await Execute(rule, blockers)
            : report.Trace.Omit(
                UpgradePhase.Plan,
                UpgradeOperation.RunRule,
                UpgradeActivityState.Blocked,
                rule.Id,
                blockers
            );
    }

    internal UpgradeCheck Check(string name, Migration rule)
    {
        if (!_rules.TryGetValue(rule.Id, out var result))
            return new UpgradeCheck(name, UpgradeCheckStatus.NotRun);
        var status = result.State switch
        {
            UpgradeActivityState.Blocked => UpgradeCheckStatus.Blocked,
            UpgradeActivityState.NotRun => UpgradeCheckStatus.NotRun,
            UpgradeActivityState.Unavailable => UpgradeCheckStatus.Unavailable,
            UpgradeActivityState.Completed or UpgradeActivityState.Skipped => UpgradeCheckStatus.Passed,
            _ => UpgradeCheckStatus.Failed,
        };
        return new UpgradeCheck(name, status) { BlockedBy = result.BlockedBy };
    }

    private ValueList<string> Blockers(Migration rule)
    {
        if (rule.Prerequisites.IsEmpty)
            return [];

        // A read-only inspection may have succeeded while the edit remained blocked.
        // Propagate the original causes once even if several paths lead to the same rule.
        return [.. rule.Prerequisites.SelectMany(Causes).Distinct(StringComparer.Ordinal)];

        IEnumerable<string> Causes(string prerequisite)
        {
            var previous = _rules[prerequisite];
            if (previous.BlockedBy.Count > 0)
                return previous.BlockedBy;
            return previous.Step?.Status == MigrationStatus.Completed ? [] : [prerequisite];
        }
    }

    private void Validate(Migration[] rules)
    {
        var registered = new HashSet<string>(_rules.Keys, StringComparer.Ordinal);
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

    private async Task<UpgradeProgress> Execute(Migration rule, ValueList<string> blockers)
    {
        var inspect = blockers.Count > 0 ? rule.AnalyzeIfBlocked : null;
        using var activity = report.Trace.Start(
            UpgradePhase.Plan,
            UpgradeOperation.RunRule,
            cancellationToken,
            rule.Id
        );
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
            result = new MigrationResult([UpgradeFinding.Failed("migration.failed", FileFailure.From(exception))]);
        }

        if (result.Status is MigrationStatus.Failed or MigrationStatus.Unavailable && rule.FailureAction is { } action)
            result = result.WithFailureAction(action);

        var step = new UpgradeStep(rule.Id, result);
        RecordStatus(result.Status);
        var state =
            inspect is not null && result.Status != MigrationStatus.Failed ? UpgradeActivityState.Blocked : step.State;
        return activity.End(state, blockers, step);
    }

    private void RecordStatus(MigrationStatus status)
    {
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
