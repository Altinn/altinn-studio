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
    TextWriter Error,
    CancellationToken CancellationToken,
    bool SkipSemanticAnalysis = false,
    string? OriginalProjectFolder = null,
    ChangeJournal? Journal = null,
    AppDescription? Source = null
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
        var report = options.Report;
        var token = options.CancellationToken;
        var pipeline = new MigrationPipeline(projectFolder, options.Journal, report, token);
        var project = new ProjectMigrations(options, projectFile, projectChecks);

        Migration? sourceBlocker = null;
        if (!projectChecks.SupportedSourceVersion() && !alreadyTargetsV9)
        {
            if (projectChecks.UneditableSourceVersion(options.Source) is not { } version)
                return WriteError(
                    $"Version(s) in project file {projectFile} are not supported for the 'v8Tov9' upgrade. "
                        + "This upgrade starts with apps on version 8.x.x and can resume apps already moved to 9.x.x. "
                        + "Please ensure Altinn.App.Api and any explicit Altinn.App.Core reference use the same supported major version.",
                    UpgradeOutcome.Unsupported
                );

            sourceBlocker = project.UneditableVersion(version);
            await pipeline.Run(sourceBlocker);
            report.Analysis = new UpgradeCheck("analysis", "blocked") { BlockedBy = [sourceBlocker.Id] };
        }

        await pipeline.Run(project.AssemblyName().Requires(sourceBlocker));
        if (pipeline.Status == MigrationStatus.Failed)
            return UpgradeOutcome.Failed;

        // The original references are needed for semantic analysis. A resumed v9 project no longer
        // has a v8 compilation and uses syntax-only detection.
        token.ThrowIfCancellationRequested();
        SemanticAnalysis? analysis = null;
        if (sourceBlocker is null && !alreadyTargetsV9 && !options.SkipSemanticAnalysis)
        {
            using var compile = report.Trace.Start(
                UpgradePhase.Analyze,
                UpgradeOperation.CompileSource,
                token,
                "csharp.analysis"
            );
            analysis = await V8CompilationLoader.LoadAsync(report, projectFolder, projectFile, token);
            report.Analysis = analysis.Compilation is null
                ? new UpgradeCheck("analysis", "unavailable", "Used syntax-only detection")
                : new UpgradeCheck("analysis", "passed");
            compile.End(
                analysis.Compilation is null ? UpgradeActivityState.Unavailable : UpgradeActivityState.Completed
            );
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

        // A known target is sufficient for the remaining conversions. Only the schema URL
        // depends on a successful restore, which can itself raise the selected version.
        string? restoredVersion = null;
        if (restore is not null)
        {
            if (await pipeline.Run(restore) == MigrationStatus.Completed)
                restoredVersion = new ProjectChecks.ProjectChecks(projectFile).AppPackageVersion();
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
            foreach (var rule in app.AfterLayouts(restoredVersion))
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
