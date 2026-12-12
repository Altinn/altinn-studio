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

/// <summary>One rule's decisions and proposed edits, captured before publication.</summary>
internal sealed class MigrationResult
{
    public MigrationResult(IReadOnlyList<UpgradeFinding>? findings = null, IReadOnlyList<DocumentEdit>? edits = null)
    {
        Findings = findings?.ToImmutableArray() ?? [];
        Edits = edits?.ToImmutableArray() ?? [];
        Status = Outcome(Findings);
        if (Status == MigrationStatus.Failed && Edits.Count != 0)
            throw new InvalidOperationException("A failed migration cannot propose edits.");
    }

    internal static MigrationResult Unavailable(UpgradeFinding failure, params UpgradeFinding[] findings)
    {
        if (!failure.IsFailure)
            throw new ArgumentException("Unavailable input requires a failure.", nameof(failure));
        return new MigrationResult([.. findings, failure]) { Status = MigrationStatus.Unavailable };
    }

    internal static MigrationResult Grouped(IReadOnlyList<UpgradePart> parts, IReadOnlyList<DocumentEdit> edits)
    {
        if (parts.Count == 0 || parts.DistinctBy(part => part.Id, StringComparer.Ordinal).Count() != parts.Count)
            throw new ArgumentException("A batch requires distinct checks.", nameof(parts));
        return new MigrationResult([.. parts.SelectMany(part => part.Findings)], edits)
        {
            Parts = parts.ToImmutableArray(),
        };
    }

    internal IReadOnlyList<UpgradePart> Parts { get; private init; } = [];
    public MigrationStatus Status { get; private init; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    public IReadOnlyList<DocumentEdit> Edits { get; }

    internal MigrationResult WithFailureAction(UpgradeFinding action)
    {
        if (Status is not (MigrationStatus.Unavailable or MigrationStatus.Failed) || !action.RequiresManualWork)
            throw new InvalidOperationException("Expected a manual action for a failed rule.");

        if (Parts.Count == 0)
            return new MigrationResult([.. Findings, action]) { Status = Status };

        var failed = Parts.First(part => part.Findings.Any(f => f.IsFailure));
        return Grouped(
            [.. Parts.Select(part => part == failed ? new UpgradePart(part.Id, [.. part.Findings, action]) : part)],
            []
        );
    }

    // Some deleted documents leave a now-unused parent folder. Do not prune siblings, even
    // when empty. The journal records which of the proposed folders actually disappeared.
    internal IReadOnlyList<string> RetireIfEmpty { get; private init; } = [];

    internal MigrationResult WithEdits(IReadOnlyList<DocumentEdit> edits, IReadOnlyList<string>? retireIfEmpty = null)
    {
        if (edits.Count == 0)
            return this;
        if (Edits.Count != 0 || Status is MigrationStatus.Unavailable or MigrationStatus.Failed)
            throw new InvalidOperationException("Only a successful plan without an edit batch can accept edits.");
        return new MigrationResult(Findings, edits)
        {
            Parts = Parts,
            RetireIfEmpty = retireIfEmpty?.ToImmutableArray() ?? [],
        };
    }

    private static MigrationStatus Outcome(IReadOnlyList<UpgradeFinding> findings)
    {
        if (findings.Any(f => f.IsFailure))
            return MigrationStatus.Failed;
        return findings.Any(f => f.RequiresManualWork) ? MigrationStatus.Manual : MigrationStatus.Completed;
    }

    public bool RequiresManualFollowUp => Status == MigrationStatus.Manual;
}
