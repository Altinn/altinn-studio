using Altinn.Studio.Cli.Upgrade;
using static Altinn.Studio.StudioctlServer.Studioctl.Endpoints;

namespace Studioctl.Tests.Upgrade;

internal static class OldResponses
{
    internal static IEnumerable<UpgradeStepResponse> ProjectSteps(
        IReadOnlyList<UpgradeStep> steps,
        CheckoutPaths? paths = null
    )
    {
        foreach (var step in steps)
        {
            if (step.OmitWhenEmpty && step.Findings.Count == 0)
                continue;
            yield return ToStepResponse(step, paths);
        }
    }

    internal static UpgradeStepResponse ToStepResponse(UpgradeStep step, CheckoutPaths? paths = null)
    {
        if (step.Findings.Count > 0)
            return new(step.Name, [.. step.Findings.Select(f => ToMessageResponse(f, paths))]);

        var message =
            step.EditCount > 0
                ? new UpgradeMessageResponse($"Updated {step.EditCount} file(s)", "OK")
                : new UpgradeMessageResponse(step.CleanMessage, "SKIP");
        return new(step.Name, [message]);
    }

    internal static UpgradeMessageResponse ToMessageResponse(UpgradeFinding finding, CheckoutPaths? paths = null) =>
        new(paths?.Local(finding.Message) ?? finding.Message, ToWire(finding.Kind));

    private static string ToWire(UpgradeFindingKind kind) =>
        kind switch
        {
            UpgradeFindingKind.Failed => "FAIL",
            UpgradeFindingKind.Manual => "TODO",
            UpgradeFindingKind.Warning => "WARN",
            UpgradeFindingKind.Changed or UpgradeFindingKind.Checked => "OK",
            UpgradeFindingKind.Unchanged => "SKIP",
            _ => "INFO",
        };
}
