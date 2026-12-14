using System.Collections.Immutable;
using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Final result of one upgrade execution, projected directly onto the buffered HTTP/CLI response.</summary>
internal sealed record AppUpgradeResult(
    bool IsValid,
    int ExitCode,
    string Message,
    string Output,
    string Error,
    UpgradeOutcome Outcome = UpgradeOutcome.Failed,
    UpgradeFinding? Problem = null,
    IReadOnlyList<UpgradeStep>? Steps = null,
    UpgradeStep? StagingStep = null,
    IReadOnlyList<UpgradeChange>? Changes = null,
    IReadOnlySet<string>? StagedPaths = null,
    IReadOnlyList<UpgradeProgress>? Events = null,
    CheckoutPaths? Paths = null
)
{
    public IReadOnlyList<UpgradeStep> Steps { get; init; } = Steps ?? [];
    public IReadOnlyList<UpgradeChange> Changes { get; init; } = Changes ?? [];
    public IReadOnlyList<UpgradeProgress> Events { get; init; } = Events ?? [];
    public IReadOnlyList<UpgradeFinding> Findings => Steps.SelectMany(step => step.Findings).ToImmutableArray();

    public static AppUpgradeResult Invalid(string message) => new(false, 1, message, "", "");

    public static AppUpgradeResult From(
        UpgradeOutcome outcome,
        UpgradeReport report,
        UpgradePlan? plan = null,
        UpgradeStep? stagingStep = null,
        IReadOnlySet<string>? stagedPaths = null,
        UpgradeFinding? problem = null
    )
    {
        var effectiveProblem = problem ?? plan?.Problem;
        var paths = plan?.Paths;
        var events = report.Events;
        var steps = plan?.Steps ?? [];
        var changes = plan?.Changes ?? [];

        if (outcome == UpgradeOutcome.Refused && effectiveProblem is not null)
        {
            return new AppUpgradeResult(
                IsValid: false,
                ExitCode: 1,
                Message: effectiveProblem.Message,
                Output: "",
                Error: "",
                Outcome: outcome,
                Problem: effectiveProblem,
                Steps: steps,
                StagingStep: stagingStep,
                Changes: changes,
                StagedPaths: stagedPaths,
                Events: events,
                Paths: paths
            );
        }

        var (code, message) = outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed"),
            UpgradeOutcome.Manual => (3, "upgrade completed"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };

        var output = plan?.Output ?? "";
        var error = plan?.Error ?? "";

        if (effectiveProblem is not null)
        {
            var diagnostic = effectiveProblem.Message;
            error += (paths?.Local(diagnostic) ?? diagnostic) + Environment.NewLine;
        }

        if (plan is not null && steps.Count == 0 && stagingStep is { Findings: [{ IsFailure: false } staging] })
        {
            output += "Staging changes" + Environment.NewLine;
            output += (paths?.Local(staging.Message) ?? staging.Message) + Environment.NewLine;
        }

        if (plan?.MigrationBlocked == true)
            message = "Upgrade stopped before application";

        return new AppUpgradeResult(
            IsValid: true,
            ExitCode: code,
            Message: message,
            Output: output,
            Error: error,
            Outcome: outcome,
            Problem: effectiveProblem,
            Steps: steps,
            StagingStep: stagingStep,
            Changes: changes,
            StagedPaths: stagedPaths,
            Events: events,
            Paths: paths
        );
    }
}
