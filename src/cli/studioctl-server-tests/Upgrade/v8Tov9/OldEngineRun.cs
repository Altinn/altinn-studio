using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Runs the legacy v8-to-v9 <see cref="UpgradeEngine"/> directly (plan + apply) for tests of the old engine after the
/// host switches v9 to UpgradeV2.
/// </summary>
internal sealed record OldEngineResult(
    bool IsValid,
    int ExitCode,
    string Message,
    string Output,
    string Error,
    UpgradeFinding? Problem,
    IReadOnlyList<UpgradeStep> Steps,
    IReadOnlyList<UpgradeFinding> Findings,
    CheckoutPaths? Paths
)
{
    public IEnumerable<Endpoints.UpgradeStepResponse> ProjectedSteps => OldResponses.ProjectSteps(Steps, Paths);

    public static async Task<OldEngineResult> RunV9Async(
        string projectFolder,
        string? studioRoot = null,
        bool convertPackageReferences = false,
        Func<string, string, CancellationToken, Task<UpgradeFinding?>>? findSdkProblem = null,
        CancellationToken cancellationToken = default
    )
    {
        var engine = findSdkProblem is null ? new UpgradeEngine() : new UpgradeEngine(findSdkProblem);
        using var plan = await engine.Plan(
            new UpgradeRequest(projectFolder, UpgradeTarget.V9, studioRoot, convertPackageReferences),
            cancellationToken: cancellationToken
        );

        if (plan.Outcome == UpgradeOutcome.Refused && plan.Problem is { } refusal)
            return new OldEngineResult(
                false,
                1,
                refusal.Message,
                "",
                "",
                refusal,
                plan.Steps,
                plan.Findings,
                plan.Paths
            );

        if (plan.CanApply)
            plan.Apply(cancellationToken: cancellationToken);

        var (code, message) = plan.Outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed"),
            UpgradeOutcome.Manual => (3, "upgrade completed"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };
        if (plan.MigrationBlocked)
            message = "Upgrade stopped before application";

        var error = plan.Error;
        if (plan.Problem is { } problem)
            error += (plan.Paths?.Local(problem.Message) ?? problem.Message) + Environment.NewLine;

        return new OldEngineResult(
            true,
            code,
            message,
            plan.Output,
            error,
            plan.Problem,
            plan.Steps,
            plan.Findings,
            plan.Paths
        );
    }
}
