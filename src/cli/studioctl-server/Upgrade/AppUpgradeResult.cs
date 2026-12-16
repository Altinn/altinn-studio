using System.Collections.Immutable;
using Altinn.Studio.Cli.UpgradeV2;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal enum AppUpgradeProgressState
{
    Started,
    Completed,
    Manual,
    Skipped,
    Blocked,
    Failed,
    Cancelled,
}

/// <summary>
/// Live progress notification for one host stage or upgrade step. Subscribers receive a
/// <see cref="AppUpgradeProgressState.Started"/> event followed by one terminal event carrying any resulting step.
/// </summary>
internal sealed record AppUpgradeProgress(
    string Id,
    string Name,
    AppUpgradeProgressState State,
    UpgradeStep? Step = null
);

/// <summary>One net file change proposed by an upgrade, with the migrations that made it in order.</summary>
internal sealed record AppFileChange(string Path, FileOperation Operation, IReadOnlyList<string> Owners);

/// <summary>Final result of one upgrade execution, projected directly onto the buffered HTTP/CLI response.</summary>
internal sealed record AppUpgradeResult(
    bool IsValid,
    int ExitCode,
    string Message,
    UpgradeOutcome Outcome = UpgradeOutcome.Failed,
    Finding? Problem = null,
    IReadOnlyList<UpgradeStep>? Steps = null,
    UpgradeStep? StagingStep = null,
    IReadOnlyList<AppFileChange>? Changes = null,
    IReadOnlySet<string>? StagedPaths = null,
    IReadOnlyList<AppUpgradeProgress>? Events = null
)
{
    public string Output => "";
    public string Error => IsValid && Problem is not null ? Problem.Message + Environment.NewLine : "";
    public IReadOnlyList<UpgradeStep> Steps { get; init; } = Steps ?? [];
    public IReadOnlyList<AppFileChange> Changes { get; init; } = Changes ?? [];
    public IReadOnlyList<AppUpgradeProgress> Events { get; init; } = Events ?? [];
    public IReadOnlyList<Finding> Findings => Steps.SelectMany(step => step.Findings).ToImmutableArray();

    public static AppUpgradeResult Invalid(string message) => new(false, 1, message);

    public static AppUpgradeResult From(
        UpgradeOutcome outcome,
        IReadOnlyList<AppUpgradeProgress> events,
        IReadOnlyList<UpgradeStep>? steps = null,
        IReadOnlyList<AppFileChange>? changes = null,
        UpgradeStep? stagingStep = null,
        IReadOnlySet<string>? stagedPaths = null,
        Finding? problem = null,
        bool migrationBlocked = false
    )
    {
        var finalSteps = steps ?? [];
        var finalChanges = changes ?? [];

        if (outcome == UpgradeOutcome.Refused && problem is not null)
        {
            return new AppUpgradeResult(
                IsValid: false,
                ExitCode: 1,
                Message: problem.Message,
                Outcome: outcome,
                Problem: problem,
                Steps: finalSteps,
                StagingStep: stagingStep,
                Changes: finalChanges,
                StagedPaths: stagedPaths,
                Events: events
            );
        }

        var (code, message) = outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed"),
            UpgradeOutcome.Manual => (3, "upgrade completed"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };

        if (migrationBlocked)
            message = "Upgrade stopped before application";

        return new AppUpgradeResult(
            IsValid: true,
            ExitCode: code,
            Message: message,
            Outcome: outcome,
            Problem: problem,
            Steps: finalSteps,
            StagingStep: stagingStep,
            Changes: finalChanges,
            StagedPaths: stagedPaths,
            Events: events
        );
    }
}
