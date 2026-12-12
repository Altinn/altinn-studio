using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade;

/// <summary>Exercise the public message contract from the same decisions used for planning.</summary>
internal static class UpgradeResponseAssertions
{
    extension(UpgradeReport report)
    {
        internal void Record(string id, MigrationResult result)
        {
            using var activity = report.Trace.Start(
                UpgradePhase.Plan,
                UpgradeOperation.RunRule,
                TestContext.Current.CancellationToken,
                id
            );
            var step = new UpgradeStep(id, result);
            activity.End(step.State, step: step);
        }

        internal IReadOnlyList<RenderedUpgradeStep> RenderedSteps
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
        internal IReadOnlyList<UpgradeMessage> Messages => [.. UpgradePresentation.RenderFindings(result.Findings)];

        internal IReadOnlyList<string> Todos => result.TextsOfStatus(UpgradeMessageStatus.Todo);
        internal IReadOnlyList<string> Warnings => result.TextsOfStatus(UpgradeMessageStatus.Warning);

        private IReadOnlyList<string> TextsOfStatus(UpgradeMessageStatus status) =>
            [.. result.Messages.Where(message => message.Status == status).Select(static message => message.Text)];
    }
}
