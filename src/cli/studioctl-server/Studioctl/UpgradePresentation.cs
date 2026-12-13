using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>
/// Thin projection from internal steps and findings onto the existing buffered CLI contract.
/// Rules supply their own step labels and co-located finding messages.
/// </summary>
internal static class UpgradePresentation
{
    public static IEnumerable<RenderedUpgradeStep> Steps(AppUpgradeResult result)
    {
        if (result.Summary is not { Steps: { Count: > 0 } steps } summary)
            yield break;
        foreach (var step in Steps(steps, result.Paths))
            yield return step;
        if (summary.StagingStep is { Findings: [{ IsFailure: false }] } staging)
            yield return Render(staging, result.Paths);
    }

    internal static IEnumerable<RenderedUpgradeStep> Steps(
        IReadOnlyList<UpgradeStep> steps,
        CheckoutPaths? paths = null
    )
    {
        foreach (var step in steps)
        {
            if (step.OmitWhenEmpty && step.Findings.Count == 0)
                continue;
            yield return Render(step, paths);
        }
    }

    internal static RenderedUpgradeStep Render(UpgradeStep step, CheckoutPaths? paths = null)
    {
        if (step.Findings.Count > 0)
            return new(step.RuleId, step.Name, [.. RenderFindings(step.Findings, paths)]);

        var message =
            step.EditCount > 0
                ? new UpgradeMessage($"Updated {step.EditCount} file(s)", UpgradeMessageStatus.Ok)
                : new UpgradeMessage(step.CleanMessage, UpgradeMessageStatus.Skip);
        return new(step.RuleId, step.Name, [message]);
    }

    internal static IEnumerable<UpgradeMessage> RenderFindings(
        IReadOnlyList<UpgradeFinding> findings,
        CheckoutPaths? paths = null
    ) => findings.Select(finding => Message(finding, paths));

    internal static UpgradeMessage Message(UpgradeFinding finding, CheckoutPaths? paths = null) =>
        new(paths?.Local(finding.Message) ?? finding.Message, Status(finding.Kind));

    internal static string Problem(UpgradeFinding finding) => finding.Message;

    private static UpgradeMessageStatus Status(UpgradeFindingKind kind) =>
        kind switch
        {
            UpgradeFindingKind.Failed => UpgradeMessageStatus.Failed,
            UpgradeFindingKind.Manual => UpgradeMessageStatus.Todo,
            UpgradeFindingKind.Warning => UpgradeMessageStatus.Warning,
            UpgradeFindingKind.Changed or UpgradeFindingKind.Checked => UpgradeMessageStatus.Ok,
            UpgradeFindingKind.Unchanged => UpgradeMessageStatus.Skip,
            _ => UpgradeMessageStatus.Info,
        };
}
