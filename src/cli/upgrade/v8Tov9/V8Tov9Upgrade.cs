using Altinn.Studio.AppUpgrade.v8Tov9.CSharpApiMigration;

namespace Altinn.Studio.AppUpgrade.v8Tov9;

internal sealed record V8Tov9UpgradeOptions(
    string ProjectFolder,
    string ProjectFile,
    int TargetMajorVersion,
    string TargetFramework,
    bool SkipCsprojUpgrade,
    bool ConvertPackageReferences,
    string? StudioRoot,
    UpgradeReport Report,
    TextWriter Error,
    CancellationToken CancellationToken,
    bool SkipSemanticAnalysis = false,
    string? OriginalProjectFolder = null,
    ChangeJournal? Journal = null
);

/// <summary>
/// Orders the v9 phases and their prerequisites. File edits and diagnostics belong to the rules.
/// </summary>
internal static class V8Tov9Upgrade
{
    internal static async Task<UpgradeOutcome> Run(V8Tov9UpgradeOptions options)
    {
        UpgradeOutcome WriteError(string message, UpgradeOutcome outcome = UpgradeOutcome.Failed)
        {
            options.Error.WriteLine(message);
            return outcome;
        }

        var projectFolder = options.ProjectFolder;
        if (!Directory.Exists(projectFolder))
            return WriteError($"Project folder does not exist: {projectFolder}");

        FileAttributes attr = File.GetAttributes(projectFolder);
        if ((attr & FileAttributes.Directory) != FileAttributes.Directory)
            return WriteError($"Project folder is not a directory: {projectFolder}");

        var projectFile = Path.Combine(projectFolder, options.ProjectFile);
        if (!File.Exists(projectFile))
            return WriteError($"Project file does not exist: {projectFile}");

        var projectChecks = new ProjectChecks.ProjectChecks(projectFile);
        var alreadyTargetsV9 = projectChecks.IsTargetVersion();
        var usesProjectReferences = projectChecks.HasAltinnProjectReferences();
        if (!projectChecks.SupportedSourceVersion() && !alreadyTargetsV9)
            return WriteError(
                $"Version(s) in project file {projectFile} are not supported for the 'v8Tov9' upgrade. "
                    + "This upgrade starts with apps on version 8.x.x and can resume apps already moved to 9.x.x. "
                    + "Please ensure Altinn.App.Api and any explicit Altinn.App.Core reference use the same supported major version.",
                UpgradeOutcome.Unsupported
            );

        var report = options.Report;
        var token = options.CancellationToken;
        var pipeline = new MigrationPipeline(projectFolder, options.Journal, report, token);
        var project = new ProjectMigrations(options, projectFile, projectChecks);
        await pipeline.Run(project.AssemblyName());
        if (pipeline.Status == MigrationStatus.Failed)
            return UpgradeOutcome.Failed;

        // The original references are needed for semantic analysis. A resumed v9 project no longer
        // has a v8 compilation and uses syntax-only detection.
        token.ThrowIfCancellationRequested();
        report.PhaseStarted?.Invoke("Analyze");
        SemanticAnalysis? analysis = null;
        if (!alreadyTargetsV9 && !options.SkipSemanticAnalysis)
        {
            analysis = await V8CompilationLoader.LoadAsync(report, projectFolder, projectFile, token);
            report.Analysis = analysis.Compilation is null
                ? new UpgradeCheck("analysis", "unavailable", "Used syntax-only detection")
                : new UpgradeCheck("analysis", "passed");
        }
        var source = new CSharpMigrations(projectFile, analysis?.Compilation);

        report.PhaseStarted?.Invoke("Plan");
        if (!options.SkipCsprojUpgrade && await pipeline.Run(project.Framework()) != MigrationStatus.Completed)
        {
            report.CanApply = false;
            return Outcome(pipeline.Status);
        }
        await pipeline.Run(project.References());
        await pipeline.Run(source.BeforeRestore());

        string? appPackageVersion = null;
        if (pipeline.Status == MigrationStatus.Failed)
            return UpgradeOutcome.Failed;
        if (!options.SkipCsprojUpgrade && !options.ConvertPackageReferences && !usesProjectReferences)
        {
            if (await pipeline.Run(project.ResolveDependencies()) != MigrationStatus.Completed)
            {
                report.Restore = new UpgradeCheck("restore", "failed");
                report.CanApply = false;
                return Outcome(pipeline.Status);
            }
            report.Restore = new UpgradeCheck("restore", "passed");
            appPackageVersion = new ProjectChecks.ProjectChecks(projectFile).AppPackageVersion();
        }

        await pipeline.Run(source.AfterRestore());
        var app = new AppMigrations(projectFolder, projectFile, source);
        await pipeline.Run(app.BeforeLayouts());
        await pipeline.Run(new LayoutMigrations(projectFolder).Rules());
        await pipeline.Run(app.AfterLayouts(appPackageVersion));
        await pipeline.Run(
            GeneratedTypeReferenceFinalizer.Rule(
                source.Scanner,
                options.SkipSemanticAnalysis,
                ct => TargetProjectLoader.LoadAsync(projectFolder, projectFile, ct)
            )
        );
        return Outcome(pipeline.Status);
    }

    private static UpgradeOutcome Outcome(MigrationStatus status) =>
        status switch
        {
            MigrationStatus.Completed => UpgradeOutcome.Completed,
            MigrationStatus.Manual => UpgradeOutcome.Manual,
            _ => UpgradeOutcome.Failed,
        };
}
