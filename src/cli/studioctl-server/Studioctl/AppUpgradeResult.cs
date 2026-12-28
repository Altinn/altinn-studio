using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Final result of one upgrade execution, projected directly onto the buffered HTTP/CLI response.</summary>
internal sealed record AppUpgradeResult(
    bool IsValid,
    int ExitCode,
    string Message,
    Finding? Problem = null,
    IReadOnlyList<UpgradeStep>? Steps = null,
    UpgradeStep? StagingStep = null,
    AppUpgradeReport? Report = null
)
{
    public string Error => IsValid && Problem is not null ? Problem.Message + Environment.NewLine : "";
    public IReadOnlyList<UpgradeStep> Steps { get; init; } = Steps ?? [];

    public static AppUpgradeResult Invalid(string message) => new(false, 1, message);

    public static AppUpgradeResult From(
        AppUpgradeRequest request,
        UpgradeOutcome outcome,
        UpgradePlan? plan = null,
        UpgradeStep? stagingStep = null,
        Finding? problem = null,
        IReadOnlySet<AppPath>? applied = null
    )
    {
        var report = request.IncludeReport
            ? AppUpgradeReport.From(request, outcome, plan, stagingStep, problem, applied)
            : null;
        if (outcome == UpgradeOutcome.Refused && problem is not null)
            return new(request.IncludeReport, 1, problem.Message, problem, plan?.Steps, stagingStep, report);

        var (code, message) = outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed"),
            UpgradeOutcome.Manual => (3, "upgrade completed"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };

        if (request.DryRun)
            message = outcome switch
            {
                UpgradeOutcome.Completed => "upgrade preview completed",
                UpgradeOutcome.Manual => "upgrade preview requires manual work",
                _ => "upgrade preview failed",
            };
        else if (outcome == UpgradeOutcome.Manual && plan?.HasBlockedMigrations == true)
            message =
                $"The app will not build until you finish the work blocking the migrations and run 'studioctl app upgrade {request.Kind}' again.";
        else if (plan is { Changes.Count: 0, HasBlockedMigrations: true })
            message = "Upgrade stopped before application";

        return new(true, code, message, problem, plan?.Steps, stagingStep, report);
    }
}
