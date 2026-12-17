using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Final result of one upgrade execution, projected directly onto the buffered HTTP/CLI response.</summary>
internal sealed record AppUpgradeResult(
    bool IsValid,
    int ExitCode,
    string Message,
    Finding? Problem = null,
    IReadOnlyList<UpgradeStep>? Steps = null,
    UpgradeStep? StagingStep = null
)
{
    public string Error => IsValid && Problem is not null ? Problem.Message + Environment.NewLine : "";
    public IReadOnlyList<UpgradeStep> Steps { get; init; } = Steps ?? [];

    public static AppUpgradeResult Invalid(string message) => new(false, 1, message);

    public static AppUpgradeResult From(
        UpgradeOutcome outcome,
        IReadOnlyList<UpgradeStep>? steps = null,
        UpgradeStep? stagingStep = null,
        Finding? problem = null,
        bool migrationBlocked = false
    )
    {
        if (outcome == UpgradeOutcome.Refused && problem is not null)
            return new(false, 1, problem.Message, problem, steps, stagingStep);

        var (code, message) = outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed"),
            UpgradeOutcome.Manual => (3, "upgrade completed"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };

        if (migrationBlocked)
            message = "Upgrade stopped before application";

        return new(true, code, message, problem, steps, stagingStep);
    }
}
