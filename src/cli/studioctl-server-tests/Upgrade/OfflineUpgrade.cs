using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade;

/// <summary>Runs the file and syntax rules without loading a project or resolving dependencies.</summary>
internal sealed class OfflineUpgrade : AppSource
{
    // Small fixtures operate directly on their files. A workspace already captured its own source.
    internal static AppDescription Describe(string folder)
    {
        var reader = new AppDescriptionReader();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/');
            if (TryCreatePath(relative, out var path) && reader.Needs(path))
                reader.Read(path, File.ReadAllBytes(file));
        }
        return reader.Build();
    }

    public static Task<UpgradeOutcome> Run(UpgradeWorkspace workspace, UpgradeReport report, CancellationToken token) =>
        Run(workspace.Root, workspace.Description, report, TextWriter.Null, workspace.Journal, token);

    public static Task<UpgradeOutcome> Run(string folder, UpgradeReport? report = null, TextWriter? error = null) =>
        Run(
            folder,
            Describe(folder),
            report ?? new UpgradeReport(),
            error ?? TextWriter.Null,
            null,
            TestContext.Current.CancellationToken
        );

    private static async Task<UpgradeOutcome> Run(
        string folder,
        AppDescription source,
        UpgradeReport report,
        TextWriter error,
        ChangeJournal? journal,
        CancellationToken cancellationToken
    )
    {
        var outcome = await V8Tov9Upgrade.Run(
            new V8Tov9UpgradeOptions(
                folder,
                AppPaths.Project,
                9,
                "net11.0",
                SkipCsprojUpgrade: true,
                ConvertPackageReferences: false,
                StudioRoot: null,
                Report: report,
                CancellationToken: cancellationToken,
                Source: source,
                SkipSemanticAnalysis: true,
                Journal: journal
            )
        );
        if (report.Problem is { } problem)
            await error.WriteLineAsync(UpgradePresentation.Problem(problem));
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
