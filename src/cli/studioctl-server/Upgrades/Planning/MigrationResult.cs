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

/// <summary>Remove an obsolete folder only if empty. A layout tree can own empty descendants too.</summary>
internal sealed record DirectoryRetirement(string Path, bool IncludeEmptyDescendants = false);

/// <summary>One rule's decisions and proposed edits, captured before publication.</summary>
internal sealed class MigrationResult
{
    public MigrationResult(
        IReadOnlyList<UpgradeFinding>? findings = null,
        IReadOnlyList<DocumentEdit>? edits = null,
        IReadOnlyList<DirectoryRetirement>? retirements = null
    )
    {
        Findings = findings?.ToImmutableArray() ?? [];
        Edits = edits?.ToImmutableArray() ?? [];
        Retirements = retirements?.ToImmutableArray() ?? [];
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
    public IReadOnlyList<DocumentEdit> Edits { get; }
    public IReadOnlyList<DirectoryRetirement> Retirements { get; }
    public bool HasChanges => Edits.Count != 0 || Retirements.Count != 0;

    internal MigrationResult WithFailureAction(UpgradeFinding action)
    {
        if (Status is not (MigrationStatus.Unavailable or MigrationStatus.Failed) || !action.RequiresManualWork)
            throw new InvalidOperationException("Expected a manual action for a failed rule.");

        return new MigrationResult([.. Findings, action]) { Status = Status };
    }

    // A helper can contribute more edits to the same input revision. The journal validates
    // destinations across the entire batch before it installs the first document.
    internal MigrationResult WithAdditionalEdits(IReadOnlyList<DocumentEdit> edits)
    {
        if (edits.Count == 0)
            return this;
        if (Status is MigrationStatus.Unavailable or MigrationStatus.Failed)
            throw new InvalidOperationException("An unsuccessful migration cannot propose edits.");
        return new MigrationResult(Findings, [.. Edits, .. edits], Retirements);
    }

    private static MigrationStatus Outcome(IReadOnlyList<UpgradeFinding> findings)
    {
        if (findings.Any(f => f.IsFailure))
            return MigrationStatus.Failed;
        return findings.Any(f => f.RequiresManualWork) ? MigrationStatus.Manual : MigrationStatus.Completed;
    }

    public bool RequiresManualFollowUp => Status == MigrationStatus.Manual;
}
