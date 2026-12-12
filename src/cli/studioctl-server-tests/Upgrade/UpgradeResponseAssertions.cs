using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade;

/// <summary>Exercise the public message contract from the same decisions used for planning.</summary>
internal static class UpgradeResponseAssertions
{
    extension(UpgradeReport report)
    {
        internal IReadOnlyList<UpgradeStep> RenderedSteps
        {
            get
            {
                using var plan = new UpgradePlan(UpgradeOutcome.Completed, report, "", "");
                var run = new UpgradeRun(UpgradeKinds.V9, null);
                run.Record(plan);
                return [.. UpgradePresentation.Steps(run.Finish(plan.Outcome))];
            }
        }
    }

    extension(MigrationResult result)
    {
        internal IReadOnlyList<UpgradeMessage> Messages =>
            result.LegacyMessages.Count > 0
                ? result.LegacyMessages
                : [.. result.Findings.SelectMany(UpgradePresentation.Messages)];

        internal IReadOnlyList<string> Todos => result.TextsOfStatus(UpgradeMessageStatus.Todo);
        internal IReadOnlyList<string> Warnings => result.TextsOfStatus(UpgradeMessageStatus.Warning);

        private IReadOnlyList<string> TextsOfStatus(UpgradeMessageStatus status) =>
            [.. result.Messages.Where(message => message.Status == status).Select(static message => message.Text)];
    }
}
