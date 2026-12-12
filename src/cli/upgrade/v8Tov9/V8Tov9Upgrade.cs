using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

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
    ChangeJournal? Journal = null
);

/// <summary>
/// Orders the v9 phases and their prerequisites. File edits and diagnostics belong to the rules.
/// Only the adapter to the existing command translates the outcome into an exit code.
/// </summary>
internal static class V8Tov9Upgrade
{
    private const int ExitUnsupportedVersion = 2;

    internal static bool IsError(int code) => code is not (0 or 3);

    internal static async Task<int> RunAsync(V8Tov9UpgradeOptions options)
    {
        int WriteError(string message, int exitCode = 1)
        {
            options.Error.WriteLine(message);
            return exitCode;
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
                exitCode: ExitUnsupportedVersion
            );

        var report = options.Report;
        var token = options.CancellationToken;
        var pipeline = new MigrationPipeline(projectFolder, options.Journal, report, token);
        var project = new ProjectMigrations(options, projectFile, projectChecks);
        await pipeline.Run(project.AssemblyName());
        if (pipeline.Status == MigrationStatus.Failed)
            return 1;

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
            return ExitCode(pipeline.Status);
        }
        await pipeline.Run(project.References());
        await pipeline.Run(source.BeforeRestore());

        string? appPackageVersion = null;
        if (pipeline.Status == MigrationStatus.Failed)
            return 1;
        if (!options.SkipCsprojUpgrade && !options.ConvertPackageReferences && !usesProjectReferences)
        {
            if (await pipeline.Run(project.ResolveDependencies()) != MigrationStatus.Completed)
            {
                report.Restore = new UpgradeCheck("restore", "failed");
                report.CanApply = false;
                return ExitCode(pipeline.Status);
            }
            report.Restore = new UpgradeCheck("restore", "passed");
            appPackageVersion = new ProjectChecks.ProjectChecks(projectFile).AppPackageVersion();
        }

        await pipeline.Run(source.AfterRestore());
        var app = new AppMigrations(projectFolder, projectFile, source);
        await pipeline.Run(app.BeforeLayouts());
        await pipeline.Run(new LayoutMigrations(projectFolder).Rules());
        await pipeline.Run(app.AfterLayouts(appPackageVersion));
        if (pipeline.Status != MigrationStatus.Failed)
            await FinalizeGeneratedTypeReferencesAsync(
                report,
                source.Scanner,
                options.SkipSemanticAnalysis,
                ct => TargetProjectLoader.LoadAsync(projectFolder, projectFile, ct),
                token,
                options.Journal?.For("csharp.names") ?? default
            );
        return ExitCode(pipeline.Status);
    }

    private static int ExitCode(MigrationStatus status) =>
        status switch
        {
            MigrationStatus.Completed => 0,
            MigrationStatus.Manual => 3,
            _ => 1,
        };

    /// <summary>
    /// Optional presentation cleanup. An unavailable target build leaves generated names qualified and
    /// does not change the upgrade's outcome or the manual work reported by earlier steps.
    /// </summary>
    internal static async Task FinalizeGeneratedTypeReferencesAsync(
        UpgradeReport report,
        CSharpSourceScanner scanner,
        bool skipSemanticAnalysis,
        Func<CancellationToken, Task<TargetProjectAnalysis>> loadTarget,
        CancellationToken cancellationToken,
        CandidateWriter edits = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!GeneratedTypeReferenceFinalizer.HasReferences(scanner))
        {
            return;
        }

        var step = report.BeginStep("Generated type names", "csharp.names");
        if (skipSemanticAnalysis)
        {
            step.Skip("Kept generated type names qualified because semantic analysis is disabled.");
            return;
        }

        try
        {
            using var target = await loadTarget(cancellationToken);
            if (target.Projects.Count == 0)
            {
                step.Warning(
                    $"Kept generated type names qualified: target analysis is unavailable ({target.UnavailableReason})."
                );
                return;
            }

            var result = await GeneratedTypeReferenceFinalizer.FinalizeAsync(
                scanner,
                target.Projects,
                cancellationToken,
                edits
            );
            if (result.ChangedFiles == 0)
            {
                step.Skip(
                    result.SkipReason is { } reason
                        ? $"Kept generated type names qualified because {reason}."
                        : "Kept generated type names qualified where simplification could not be verified."
                );
            }
            else
            {
                step.Ok(
                    $"Simplified generated type names in {result.ChangedFiles} file(s) against the upgraded project's "
                        + "Debug and Release configurations."
                );
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            step.Warning(
                $"Could not finish simplifying generated type names ({exception.Message}). "
                    + "Remaining names were kept qualified."
            );
        }
    }
}
