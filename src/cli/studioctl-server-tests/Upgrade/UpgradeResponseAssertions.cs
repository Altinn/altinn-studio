using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade;

/// <summary>Exercise the public message contract from the same decisions used for planning.</summary>
internal static class UpgradeResponseAssertions
{
    internal static T RequireDetail<T>(this UpgradeFinding finding)
        where T : UpgradeDetail => Assert.IsAssignableFrom<T>(finding.Detail);

    extension(UpgradeReport report)
    {
        internal void Record(string id, MigrationResult result)
        {
            using var activity = report.Start(
                UpgradePhase.Plan,
                UpgradeOperation.RunRule,
                TestContext.Current.CancellationToken,
                id
            );
            var step = new UpgradeStep(id, result);
            activity.End(step.State, step: step);
        }

        internal IReadOnlyList<RenderedUpgradeStep> RenderedSteps => [.. UpgradePresentation.Steps(report.Steps)];
    }

    extension(MigrationResult result)
    {
        internal IReadOnlyList<UpgradeMessage> Messages => [.. UpgradePresentation.RenderFindings(result.Findings)];

        internal IReadOnlyList<string> Todos => result.TextsOfStatus(UpgradeMessageStatus.Todo);
        internal IReadOnlyList<string> Warnings => result.TextsOfStatus(UpgradeMessageStatus.Warning);

        private IReadOnlyList<string> TextsOfStatus(UpgradeMessageStatus status) =>
            [.. result.Messages.Where(message => message.Status == status).Select(static message => message.Text)];
    }
}
