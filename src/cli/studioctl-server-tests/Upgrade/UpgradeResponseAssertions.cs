using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade;

/// <summary>Exercise the public message contract from the same decisions used for planning.</summary>
internal static class UpgradeResponseAssertions
{
    extension(UpgradeReport report)
    {
        internal void Record(string id, MigrationResult result, string? name = null, string cleanMessage = "No changes")
        {
            using var scope = report.Start(id, name ?? id, TestContext.Current.CancellationToken);
            var step = new UpgradeStep(id, name ?? id, result, cleanMessage);
            scope.End(step.State, step);
        }

        internal IReadOnlyList<Endpoints.UpgradeStepResponse> RenderedSteps =>
            [
                .. report
                    .Steps.Where(static step => !(step.OmitWhenEmpty && step.Findings.Count == 0))
                    .Select(static step => Endpoints.ToStepResponse(step)),
            ];
    }

    extension(MigrationResult result)
    {
        internal IReadOnlyList<Endpoints.UpgradeMessageResponse> Messages =>
            [.. result.Findings.Select(static f => Endpoints.ToMessageResponse(f))];

        internal IReadOnlyList<string> Todos =>
            [.. result.Findings.Where(static f => f.Kind == UpgradeFindingKind.Manual).Select(static f => f.Message)];

        internal IReadOnlyList<string> Warnings =>
            [.. result.Findings.Where(static f => f.Kind == UpgradeFindingKind.Warning).Select(static f => f.Message)];
    }
}
