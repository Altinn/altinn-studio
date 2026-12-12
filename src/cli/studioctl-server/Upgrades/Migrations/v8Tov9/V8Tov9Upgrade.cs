using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record V8Tov9UpgradeOptions(
    string ProjectFolder,
    string ProjectFile,
    int TargetMajorVersion,
    string TargetFramework,
    bool SkipCsprojUpgrade,
    bool ConvertPackageReferences,
    string? StudioRoot,
    UpgradeReport Report,
    AppDescription Source,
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
        UpgradeOutcome Reject(string code, string path, UpgradeOutcome outcome = UpgradeOutcome.Failed)
        {
            options.Report.Problem = UpgradeFinding.Failed(code, new CheckoutLocation(path));
            return outcome;
        }

        var projectFolder = options.ProjectFolder;
        if (!Directory.Exists(projectFolder))
            return Reject("checkout.missingFolder", projectFolder);

        FileAttributes attr = File.GetAttributes(projectFolder);
        if ((attr & FileAttributes.Directory) != FileAttributes.Directory)
            return Reject("checkout.notDirectory", projectFolder);

        var projectFile = Path.Combine(projectFolder, options.ProjectFile);
        if (!File.Exists(projectFile))
            return Reject("checkout.missingProject", projectFile);

        var projectChecks = new ProjectChecks.ProjectChecks(options.Source);
        var alreadyTargetsV9 = projectChecks.IsTargetVersion();
        var usesProjectReferences = projectChecks.HasAltinnProjectReferences();
        var report = options.Report;
        report.Library = new UpgradeLibrary(Declared: projectChecks.DeclaredLibrary);
        var token = options.CancellationToken;
        var pipeline = new MigrationPipeline(projectFolder, options.Journal, report, token);
        var project = new ProjectMigrations(options, projectFile, projectChecks);

        Migration? sourceBlocker = null;
        if (!projectChecks.SupportedSourceVersion() && !alreadyTargetsV9)
        {
            if (projectChecks.UneditableSourceVersion is not { } version)
                return Reject("project.unsupportedSource", projectFile, UpgradeOutcome.Unsupported);

            sourceBlocker = project.UneditableVersion(version);
            await pipeline.Run(sourceBlocker);
            report.Analysis = new UpgradeCheck("analysis", UpgradeCheckStatus.Blocked)
            {
                BlockedBy = [sourceBlocker.Id],
            };
        }

        await pipeline.Run(project.AssemblyName().Requires(sourceBlocker));

        // The original references are needed for semantic analysis. A resumed v9 project no longer
        // has a v8 compilation and uses syntax-only detection.
        token.ThrowIfCancellationRequested();
        SemanticAnalysis? analysis = null;
        if (pipeline.Status == MigrationStatus.Failed)
            report.Trace.Omit(
                UpgradePhase.Analyze,
                UpgradeOperation.CompileSource,
                UpgradeActivityState.NotRun,
                "csharp.analysis"
            );
        else if (sourceBlocker is null && !alreadyTargetsV9 && !options.SkipSemanticAnalysis)
        {
            analysis = await V8CompilationLoader.LoadAsync(report, projectFolder, projectFile, token);
        }
        else
            report.Trace.Omit(
                UpgradePhase.Analyze,
                UpgradeOperation.CompileSource,
                sourceBlocker is null ? UpgradeActivityState.Skipped : UpgradeActivityState.Blocked,
                "csharp.analysis",
                sourceBlocker is null ? [] : [sourceBlocker.Id]
            );
        var source = new CSharpMigrations(projectFile, analysis?.Compilation);

        var app = new AppMigrations(projectFolder, projectFile, source);
        var framework = options.SkipCsprojUpgrade ? null : project.Framework().Requires(sourceBlocker);
        var restore =
            framework is not null && !options.ConvertPackageReferences && !usesProjectReferences
                ? project.ResolveDependencies().Requires(framework)
                : null;

        await pipeline.Run(ProjectRules());

        // The selected package floor is enough for the other conversions. Only schema URLs
        // need the actual API version from the last successful restore.
        if (restore is not null)
        {
            await pipeline.Run(restore);
            report.Restore = pipeline.Check("restore", restore);
        }
        await pipeline.Run(
            TargetRules()
                .Select(rule =>
                    rule.Kind == MigrationKind.SourceCheck ? rule : rule.Requires(framework ?? sourceBlocker)
                )
        );
        return sourceBlocker is not null && pipeline.Status is MigrationStatus.Completed or MigrationStatus.Manual
            ? UpgradeOutcome.Unsupported
            : Outcome(pipeline.Status);

        IEnumerable<Migration> ProjectRules()
        {
            if (framework is not null)
                yield return framework;
            foreach (var rule in project.References().Concat(source.BeforeRestore()))
                yield return rule.Requires(framework ?? sourceBlocker);
        }

        IEnumerable<Migration> TargetRules()
        {
            foreach (var rule in source.AfterRestore())
                yield return rule;
            foreach (var rule in app.BeforeLayouts())
                yield return rule;
            foreach (var rule in new LayoutMigrations(projectFolder).Rules())
                yield return rule;
            foreach (var rule in app.AfterLayouts(project.RestoredApi, restore))
                yield return rule;
            yield return GeneratedTypeReferenceFinalizer.Rule(
                source.Scanner,
                options.SkipSemanticAnalysis,
                ct => TargetProjectLoader.LoadAsync(projectFolder, projectFile, ct)
            );
        }
    }

    private static UpgradeOutcome Outcome(MigrationStatus status) =>
        status switch
        {
            MigrationStatus.Completed => UpgradeOutcome.Completed,
            MigrationStatus.Manual => UpgradeOutcome.Manual,
            _ => UpgradeOutcome.Failed,
        };
}
