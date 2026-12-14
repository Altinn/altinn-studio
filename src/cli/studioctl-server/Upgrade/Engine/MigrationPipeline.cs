using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Runs rules in their declared order. A missing prerequisite blocks dependent rules while
/// independent checks remain available. An unexpected failure invalidates the working copy itself.
/// </summary>
internal sealed class MigrationPipeline(
    UpgradeApp app,
    UpgradeWorkspace workspace,
    UpgradeReport report,
    CancellationToken cancellationToken
)
{
    private readonly Dictionary<string, (UpgradeStep? Step, ValueList<string> BlockedBy)> _rules = new(
        StringComparer.Ordinal
    );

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

    private async Task<(UpgradeStep? Step, ValueList<string> BlockedBy)> RunRule(Migration rule)
    {
        if (Status == MigrationStatus.Failed)
        {
            report.Omit(rule.Id, rule.Name, UpgradeProgressState.Skipped);
            return (null, []);
        }

        var blockers = Blockers(rule);
        if (blockers.Count == 0)
            return await Execute(rule, blockers);

        if (rule.RequiredForApplication)
        {
            foreach (var blocker in blockers)
                report.Withhold(blocker);
        }

        if (rule.AnalyzeIfBlocked is not null)
            return await Execute(rule, blockers);

        report.Omit(rule.Id, rule.Name, UpgradeProgressState.Blocked, blockers);
        return (null, blockers);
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

    private async Task<(UpgradeStep? Step, ValueList<string> BlockedBy)> Execute(
        Migration rule,
        ValueList<string> blockers
    )
    {
        var inspect = blockers.Count > 0 ? rule.AnalyzeIfBlocked : null;
        using var activity = report.Start(rule.Id, rule.Name, cancellationToken);
        var context = new MigrationContext(
            app,
            cancellationToken,
            rule.AllowsIntermediateWrites ? edits => workspace.ApplyEdits(rule.Id, edits) : null,
            rule.AllowsIntermediateWrites
                ? (path, before, after) => workspace.RecordExternalWrite(rule.Id, path, before, after)
                : null
        );
        MigrationResult result;
        try
        {
            result = inspect is not null
                ? new MigrationResult(findings: await inspect(app, cancellationToken))
                : await rule.Execute(context);
            cancellationToken.ThrowIfCancellationRequested();
            if (
                (inspect is not null || rule.ReadOnly)
                && (result.HasChanges || result.Findings.Any(f => f.Kind == UpgradeFindingKind.Changed))
            )
                throw new InvalidOperationException($"The read-only check for '{rule.Id}' claimed a verified edit.");

            if (
                result.Status == MigrationStatus.Unavailable
                || (rule.RequiredForApplication && result.Status == MigrationStatus.Manual)
            )
            {
                report.Withhold(rule.Id);
            }
            else if (result.Status != MigrationStatus.Failed)
            {
                workspace.ApplyEdits(rule.Id, result.Edits);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            result = new MigrationResult([UpgradeFinding.Failed("migration.failed", exception)]);
        }

        if (result.Status is MigrationStatus.Failed or MigrationStatus.Unavailable && rule.FailureAction is { } action)
            result = result.WithFailureAction(action);

        var step = new UpgradeStep(rule, result);
        RecordStatus(result.Status);
        var state =
            inspect is not null && result.Status != MigrationStatus.Failed ? UpgradeProgressState.Blocked : step.State;
        activity.End(state, step, blockers);
        return (step, blockers);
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
