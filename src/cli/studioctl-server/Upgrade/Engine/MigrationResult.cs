using System.Collections.Immutable;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// An unavailable input rules out publication but permits independent checks on an intact
/// working tree. A failure ends the run. Both yield a failed upgrade to the caller.
/// </summary>
internal enum MigrationStatus
{
    Completed,
    Manual,
    Unavailable,
    Failed,
}

/// <summary>One rule's decisions and proposed filesystem edits, captured before publication.</summary>
internal sealed class MigrationResult
{
    public MigrationResult(IReadOnlyList<UpgradeFinding>? findings = null, IReadOnlyList<WorkspaceEdit>? edits = null)
    {
        Findings = findings?.ToImmutableArray() ?? [];
        Edits = edits?.ToImmutableArray() ?? [];
        Status = Outcome(Findings);
        if (Status == MigrationStatus.Failed && HasChanges)
            throw new InvalidOperationException("A failed migration cannot propose edits.");
    }

    internal static MigrationResult Unavailable(UpgradeFinding failure, params UpgradeFinding[] findings)
    {
        if (!failure.IsFailure)
            throw new ArgumentException("Unavailable input requires a failure.", nameof(failure));
        return new MigrationResult([.. findings, failure]) { Status = MigrationStatus.Unavailable };
    }

    public MigrationStatus Status { get; private init; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    public IReadOnlyList<WorkspaceEdit> Edits { get; }
    public bool HasChanges => Edits.Count != 0;

    internal MigrationResult WithFailureAction(UpgradeFinding action)
    {
        if (Status is not (MigrationStatus.Unavailable or MigrationStatus.Failed) || !action.RequiresManualWork)
            throw new InvalidOperationException("Expected a manual action for a failed rule.");

        return new MigrationResult([.. Findings, action]) { Status = Status };
    }

    // A helper can contribute more findings or edits to the same input revision. The workspace
    // validates destinations across the entire batch before it installs the first change.
    internal MigrationResult WithAdditional(IReadOnlyList<UpgradeFinding> findings, IReadOnlyList<WorkspaceEdit> edits)
    {
        if (findings.Count == 0 && edits.Count == 0)
            return this;
        if (Status is MigrationStatus.Unavailable or MigrationStatus.Failed)
        {
            if (edits.Count != 0)
                throw new InvalidOperationException("An unsuccessful migration cannot propose edits.");
            return new MigrationResult([.. Findings, .. findings]) { Status = Status };
        }
        return new MigrationResult([.. Findings, .. findings], [.. Edits, .. edits]);
    }

    internal MigrationResult WithAdditionalEdits(IReadOnlyList<WorkspaceEdit> edits) => WithAdditional([], edits);

    private static MigrationStatus Outcome(IReadOnlyList<UpgradeFinding> findings)
    {
        if (findings.Any(f => f.IsFailure))
            return MigrationStatus.Failed;
        return findings.Any(f => f.RequiresManualWork) ? MigrationStatus.Manual : MigrationStatus.Completed;
    }

    public bool RequiresManualFollowUp => Status == MigrationStatus.Manual;
}

/// <summary>Local to one rule. Captures findings and proposed filesystem edits in discovery order.</summary>
internal sealed class MigrationResultBuilder
{
    public List<UpgradeFinding> Findings { get; } = [];
    public List<WorkspaceEdit> Edits { get; } = [];

    public MigrationResult Build() => new(Findings, Edits);
}
