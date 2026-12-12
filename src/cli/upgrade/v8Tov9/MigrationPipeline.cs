namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal enum MigrationStatus
{
    Completed,
    Manual,
    Failed,
}

/// <summary>
/// Input to one migration. Rules can return a batch of edits. File-based transformations can
/// instead publish revisions as they work, for instance to keep a Roslyn compilation in sync.
/// </summary>
internal sealed record MigrationContext(string Root, CandidateWriter Edits, CancellationToken CancellationToken);

/// <summary>One independently executable rule. Its identity is independent of display text.</summary>
internal sealed record Migration(
    string Id,
    string Name,
    string Unchanged,
    Func<MigrationContext, ValueTask<MigrationResult>> Execute,
    UpgradeMessageStatus CleanStatus = UpgradeMessageStatus.Skip
)
{
    public string? FailureGuidance { get; init; }

    public static Migration Sync(
        string id,
        string name,
        string unchanged,
        Func<MigrationContext, MigrationResult> execute
    ) => new(id, name, unchanged, context => ValueTask.FromResult(execute(context)));
}

/// <summary>
/// Runs an ordered set of rules over one candidate. A failed rule invalidates the entire plan.
/// Prerequisites can also stop a phase on a manual result, without losing the reason it stopped.
/// </summary>
internal sealed class MigrationPipeline(
    string root,
    ChangeJournal? journal,
    UpgradeReport report,
    CancellationToken cancellationToken
)
{
    private readonly HashSet<string> _started = new(StringComparer.Ordinal);

    public MigrationStatus Status { get; private set; }

    public async Task Run(IEnumerable<Migration> migrations)
    {
        foreach (var migration in migrations)
        {
            if (Status == MigrationStatus.Failed)
                break;
            await Run(migration);
        }
    }

    public async Task<MigrationStatus> Run(Migration migration)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Status == MigrationStatus.Failed)
            return Status;
        if (!_started.Add(migration.Id))
            throw new InvalidOperationException($"Duplicate migration id '{migration.Id}'.");

        var step = report.BeginStep(migration.Name, migration.Id);
        var context = new MigrationContext(root, journal?.For(migration.Id) ?? default, cancellationToken);
        MigrationResult result;
        try
        {
            result = await migration.Execute(context);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Status != MigrationStatus.Failed && result.Edits.Count != 0)
                context.Edits.Apply(result.Edits);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            result = new MigrationResult([new(FileAccessDiagnostics.Describe(exception), UpgradeMessageStatus.Failed)]);
        }

        foreach (var message in result.Messages)
            step.Add(message.Text, message.Status);
        if (result.Findings.Count != 0)
            step.Describe(result.Findings);
        else if (result.Messages.Count == 0 && result.Edits.Count > 0)
            step.Ok($"Updated {result.Edits.Count} file(s)");
        else if (result.Messages.Count == 0)
            step.Add(migration.Unchanged, migration.CleanStatus);

        var status = result.Status;
        if (status == MigrationStatus.Failed && migration.FailureGuidance is { } guidance)
            step.Add(guidance, UpgradeMessageStatus.Todo);
        if (status != MigrationStatus.Completed)
            Status = status;
        return status;
    }
}
