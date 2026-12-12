using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>How much of a v9 upgrade is available to this caller.</summary>
internal abstract record V9UpgradeMode
{
    private V9UpgradeMode() { }

    /// <summary>Upgrade the project using the app's existing kind of references.</summary>
    internal sealed record UpdateProject : V9UpgradeMode;

    /// <summary>Convert package references to projects in a local Studio checkout.</summary>
    internal sealed record UseStudioProjects(string? Root) : V9UpgradeMode;

    /// <summary>Exercise file and syntax rules without resolving dependencies or invoking the SDK.</summary>
    internal sealed record FilesOnly : V9UpgradeMode;
}

/// <summary>
/// Orders the v9 phases and their prerequisites. File edits and diagnostics belong to the rules.
/// </summary>
internal static class V8Tov9Upgrade
{
    internal static async Task<UpgradeOutcome> Run(
        UpgradeWorkspace workspace,
        V9UpgradeMode mode,
        UpgradeReport report,
        CancellationToken token
    )
    {
        UpgradeOutcome Reject(string code, string path, UpgradeOutcome outcome = UpgradeOutcome.Failed)
        {
            report.Problem = UpgradeFinding.Failed(code, new CheckoutLocation(path));
            return outcome;
        }

        var projectFolder = workspace.Root;
        var projectFile = Path.Combine(projectFolder, AppPaths.Project);
        if (!File.Exists(projectFile))
            return Reject("checkout.missingProject", projectFile);

        var projectChecks = new ProjectChecks.ProjectChecks(workspace.Description);
        var project = new ProjectMigrations(workspace.Paths, projectChecks, mode);
        var alreadyTargetsV9 = projectChecks.IsTargetVersion();
        var filesOnly = mode is V9UpgradeMode.FilesOnly;
        report.Library = project.Library;
        var pipeline = new MigrationPipeline(workspace.Journal, report, token);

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
        else if (sourceBlocker is null && !alreadyTargetsV9 && !filesOnly)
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
        var framework = filesOnly ? null : project.Framework().Requires(sourceBlocker);
        var restore =
            mode is V9UpgradeMode.UpdateProject && !projectChecks.HasAltinnProjectReferences()
                ? project.ResolveDependencies().Requires(framework)
                : null;

        await pipeline.Run(ProjectRules());
        report.Library = project.Library;

        // The selected package floor is enough for the other conversions. Only schema URLs
        // need the actual API version from the last successful restore.
        if (restore is not null)
        {
            await pipeline.Run(restore);
            report.Library = project.Library;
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
                filesOnly,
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
