using System.Collections.Immutable;
using Altinn.Studio.Cli.UpgradeV2;
using LegacyOutcome = Altinn.Studio.Cli.Upgrade.UpgradeOutcome;
using V2Step = Altinn.Studio.Cli.UpgradeV2.UpgradeStep;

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
internal sealed record AppUpgradeProgress(string Id, string Name, AppUpgradeProgressState State, V2Step? Step = null);

/// <summary>One net file change proposed by an upgrade, with the migrations that made it in order.</summary>
internal sealed record AppFileChange(string Path, FileOperation Operation, IReadOnlyList<string> Owners);

/// <summary>Final result of one upgrade execution, projected directly onto the buffered HTTP/CLI response.</summary>
internal sealed record AppUpgradeResult(
    bool IsValid,
    int ExitCode,
    string Message,
    string Output,
    string Error,
    LegacyOutcome Outcome = LegacyOutcome.Failed,
    Finding? Problem = null,
    IReadOnlyList<V2Step>? Steps = null,
    V2Step? StagingStep = null,
    IReadOnlyList<AppFileChange>? Changes = null,
    IReadOnlySet<string>? StagedPaths = null,
    IReadOnlyList<AppUpgradeProgress>? Events = null
)
{
    public IReadOnlyList<V2Step> Steps { get; init; } = Steps ?? [];
    public IReadOnlyList<AppFileChange> Changes { get; init; } = Changes ?? [];
    public IReadOnlyList<AppUpgradeProgress> Events { get; init; } = Events ?? [];
    public IReadOnlyList<Finding> Findings => Steps.SelectMany(step => step.Findings).ToImmutableArray();

    public static AppUpgradeResult Invalid(string message) => new(false, 1, message, "", "");

    public static AppUpgradeResult From(
        LegacyOutcome outcome,
        IReadOnlyList<AppUpgradeProgress> events,
        IReadOnlyList<V2Step>? steps = null,
        IReadOnlyList<AppFileChange>? changes = null,
        V2Step? stagingStep = null,
        IReadOnlySet<string>? stagedPaths = null,
        Finding? problem = null,
        string output = "",
        string error = "",
        bool migrationBlocked = false
    )
    {
        var finalSteps = steps ?? [];
        var finalChanges = changes ?? [];

        if (outcome == LegacyOutcome.Refused && problem is not null)
        {
            return new AppUpgradeResult(
                IsValid: false,
                ExitCode: 1,
                Message: problem.Message,
                Output: "",
                Error: "",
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
            LegacyOutcome.Completed => (0, "upgrade completed"),
            LegacyOutcome.Manual => (3, "upgrade completed"),
            LegacyOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };

        var finalOutput = output;
        var finalError = error;

        if (problem is not null)
            finalError += problem.Message + Environment.NewLine;

        if (finalSteps.Count == 0 && stagingStep is { Findings: [{ Kind: not FindingKind.Failed } staging] })
        {
            finalOutput += "Staging changes" + Environment.NewLine;
            finalOutput += staging.Message + Environment.NewLine;
        }

        if (migrationBlocked)
            message = "Upgrade stopped before application";

        return new AppUpgradeResult(
            IsValid: true,
            ExitCode: code,
            Message: message,
            Output: finalOutput,
            Error: finalError,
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
