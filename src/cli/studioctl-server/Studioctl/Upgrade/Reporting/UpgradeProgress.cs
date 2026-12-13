using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade;

internal enum UpgradePhase
{
    Inspect,
    Analyze,
    Plan,
    Verify,
    Apply,
    Finish,
}

internal enum UpgradeOperation
{
    WaitForService,
    CheckCheckout,
    CheckSdk,
    Copy,
    CompileSource,
    RunRule,
    Verify,
    Apply,
    Stage,
}

internal enum UpgradeActivityState
{
    Started,
    Completed,
    Manual,
    Skipped,
    Blocked,
    Unavailable,
    Failed,
    Cancelled,
    NotRun,
}

/// <summary>
/// One local observation. The phase groups related operations. A rule has the same identity
/// here, in the final decisions and in the owners of each changed file.
/// </summary>
internal sealed record UpgradeProgress(
    Guid RunId,
    int Sequence,
    UpgradePhase Phase,
    UpgradeOperation Operation,
    string? RuleId,
    UpgradeActivityState State,
    ValueList<string> BlockedBy
)
{
    /// <summary>
    /// Available when an operation produced a result. The same immutable decisions go to the final
    /// report. Keep them local because evidence and diagnostics can include application data.
    /// </summary>
    internal UpgradeStep? Step { get; init; }
}
