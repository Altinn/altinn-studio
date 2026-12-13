using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Projection onto the buffered command contract. Legacy importers emit a flat transcript.</summary>
internal sealed record AppUpgradeResult(
    bool IsValid,
    int ExitCode,
    string Message,
    string Output,
    string Error,
    UpgradeSummary? Summary = null,
    CheckoutPaths? Paths = null
)
{
    public static AppUpgradeResult Invalid(string message) => new(false, 1, message, "", "");

    public static AppUpgradeResult From(
        UpgradeSummary summary,
        string output = "",
        string error = "",
        CheckoutPaths? paths = null
    )
    {
        if (summary is { Outcome: UpgradeOutcome.Refused, Problem: { } refusal })
            return Invalid(UpgradePresentation.Problem(refusal)) with { Summary = summary };

        var (code, message) = summary.Outcome switch
        {
            UpgradeOutcome.Completed => (0, "upgrade completed"),
            UpgradeOutcome.Manual => (3, "upgrade completed"),
            UpgradeOutcome.Unsupported => (2, "upgrade failed"),
            _ => (1, "upgrade failed"),
        };
        if (summary.Problem is { } problem)
        {
            var diagnostic = UpgradePresentation.Problem(problem);
            error += (paths?.Local(diagnostic) ?? diagnostic) + Environment.NewLine;
        }

        if (summary.Assessment is { Steps.Count: 0 } && summary.Staging is { IsFailure: false } staging)
        {
            output += "Staging changes" + Environment.NewLine;
            output += string.Concat(
                UpgradePresentation.Messages(staging).Select(entry => entry.Text + Environment.NewLine)
            );
        }
        if (summary.Assessment?.MigrationBlocked == true)
            message = "Upgrade stopped before application";
        return new(true, code, message, output, error, summary, paths);
    }
}
