using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade;

/// <summary>Runs the file and syntax rules without loading a project or resolving dependencies.</summary>
internal static class OfflineUpgrade
{
    internal static readonly V8Tov9Upgrade Migrations = new(new V9UpgradeMode.FilesOnly());

    public static Task<UpgradeOutcome> Run(UpgradeWorkspace workspace, UpgradeReport report, CancellationToken token) =>
        Migrations.Run(workspace, report, token);

    public static async Task<UpgradeOutcome> Run(string folder, UpgradeReport? report = null, TextWriter? error = null)
    {
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(folder, token);
        report ??= new UpgradeReport();
        var outcome = await Run(workspace, report, token);
        if (report.CanApply && outcome is UpgradeOutcome.Completed or UpgradeOutcome.Manual)
            workspace.Apply(workspace.InspectCandidate(token), token);
        if (error is not null && report.Problem is { } problem)
            await error.WriteLineAsync(workspace.Paths.Local(UpgradePresentation.Problem(problem)));
        return outcome;
    }

    public static async Task<string> RenderedLog(string folder)
    {
        var report = new UpgradeReport();
        using var error = new StringWriter();
        await Run(folder, report, error);
        var reported = report.RenderedSteps.SelectMany(step =>
            step.Messages.Select(message => message.Text).Prepend(step.Name)
        );
        return string.Join(Environment.NewLine, reported) + error.ToString();
    }
}
