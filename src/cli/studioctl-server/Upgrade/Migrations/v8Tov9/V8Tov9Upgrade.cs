using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain;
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
/// <param name="skipBuildCheck">Leaves out the build of the upgraded app, for fixtures whose packages cannot build one.</param>
internal sealed class V8Tov9Upgrade(
    V9UpgradeMode mode,
    Func<string, string, CancellationToken, Task<UpgradeFinding?>>? findSdkProblem = null,
    bool skipBuildCheck = false
) : UpgradeMigrations
{
    private SemanticVersion? _selectedVersion;

    internal override async Task<UpgradeOutcome?> Preflight(
        string source,
        UpgradeReport report,
        CancellationToken token
    )
    {
        using var sdk = report.Start("sdk.check", "Checking .NET SDK", token);
        var project = Path.Combine(source, AppPaths.Project);
        if (!File.Exists(project))
        {
            report.Problem = UpgradeFinding.Failed(
                "checkout.missingProject",
                $"Project file does not exist: {project}"
            );
            sdk.End(UpgradeProgressState.Failed);
            return UpgradeOutcome.Failed;
        }

        // SDK selection can differ between the upgrade and the directory used to run the app.
        var probe = findSdkProblem ?? V9SdkRequirement.FindProblem;
        foreach (var directory in new[] { source, Path.GetDirectoryName(project) ?? source })
        {
            if (await probe(directory, V9SdkRequirement.MinimumVersion, token) is { } problem)
            {
                report.Problem = problem;
                sdk.End(UpgradeProgressState.Unavailable);
                return UpgradeOutcome.Refused;
            }
        }
        sdk.End();
        return null;
    }

    /// <summary>Check the final snapshot against the target that the migration actually selected.</summary>
    internal override UpgradeFinding? VerifyTarget(AppDescription source, AppDescription candidate) =>
        _selectedVersion is { } selected ? VerifyTarget(selected, source, candidate) : null;

    internal static UpgradeFinding? VerifyTarget(
        SemanticVersion selected,
        AppDescription source,
        AppDescription candidate
    )
    {
        if (new ProjectChecks(source).PreservesPackageTarget(candidate, selected))
            return null;

        return UpgradeFinding.Failed(
            "project.packageTargetMismatch",
            $"The planned {AppPaths.Project} does not preserve the app package references at version {selected.Value} or later within v{selected.Major}. Check Altinn.App.Api and Altinn.App.Core. No changes were applied.",
            [UpgradeEvidence.File(AppPaths.Project)]
        );
    }

    internal override async Task<UpgradeOutcome> Run(
        UpgradeWorkspace workspace,
        UpgradeReport report,
        CancellationToken token
    )
    {
        UpgradeOutcome Reject(string code, string message, UpgradeOutcome outcome = UpgradeOutcome.Failed)
        {
            report.Problem = UpgradeFinding.Failed(code, message);
            return outcome;
        }

        var app = UpgradeApp.From(workspace);
        if (!File.Exists(app.ProjectFile))
            return Reject("checkout.missingProject", $"Project file does not exist: {app.ProjectFile}");

        var studioRoot = mode is V9UpgradeMode.UseStudioProjects studio ? studio.Root : null;
        var projectChecks = ProjectChecks.ForApp(app, studioRoot);
        var project = new ProjectMigrations(app, projectChecks, mode);
        var alreadyTargetsV9 = projectChecks.IsTargetVersion();
        var filesOnly = mode is V9UpgradeMode.FilesOnly;
        var pipeline = new MigrationPipeline(app, workspace, report, token);

        Migration? sourceBlocker = null;
        if (!projectChecks.SupportedSourceVersion() && !alreadyTargetsV9)
        {
            if (projectChecks.UneditableSourceVersion is null)
                return Reject(
                    "project.unsupportedSource",
                    $"Version(s) in project file {app.ProjectFile} are not supported for the 'v8Tov9' upgrade. "
                        + "This upgrade starts with apps on version 8.x.x and can resume apps already moved to 9.x.x. "
                        + "Please ensure Altinn.App.Api and any explicit Altinn.App.Core reference use the same supported major version.",
                    UpgradeOutcome.Unsupported
                );

            sourceBlocker = project.UneditableVersion();
            await pipeline.Run(sourceBlocker);
        }

        await pipeline.Run(project.AssemblyName().Requires(sourceBlocker));

        // The original references are needed for semantic analysis. A resumed v9 project no longer
        // has a v8 compilation and uses syntax-only detection. When we hydrate v8 source, overlap
        // NuGet target discovery with the v8 restore and compilation.
        token.ThrowIfCancellationRequested();
        CSharpMigrations source;
        Migration? framework;
        using (var prefetchCts = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            Task<PackageTarget>? prefetched = null;
            try
            {
                if (pipeline.Status == MigrationStatus.Failed)
                    report.Omit("csharp.analysis", "Semantic analysis", UpgradeProgressState.Skipped);
                else if (sourceBlocker is null && !alreadyTargetsV9 && !filesOnly)
                {
                    if (mode is V9UpgradeMode.UpdateProject && !projectChecks.HasAltinnProjectReferences())
                        prefetched = project.PrefetchPackageTarget(prefetchCts.Token);
                    await app.HydrateSource(report, CSharpMigrations.ValidateV8Source, token);
                }
                else
                    report.Omit(
                        "csharp.analysis",
                        "Semantic analysis",
                        sourceBlocker is null ? UpgradeProgressState.Skipped : UpgradeProgressState.Blocked,
                        sourceBlocker is null ? [] : [sourceBlocker.Id]
                    );

                source = new CSharpMigrations(app);
                framework = filesOnly ? null : project.Framework().Requires(sourceBlocker);
                await pipeline.Run(ProjectRules());
            }
            finally
            {
                if (prefetched is not null)
                {
                    if (!prefetched.IsCompleted)
                        await prefetchCts.CancelAsync();
                    try
                    {
                        await prefetched;
                    }
                    catch (Exception)
                    {
                        // Observed when project.framework returned early or the run was canceled.
                    }
                }
            }
        }

        _selectedVersion = project.SelectedVersion;
        // Altinn.Codelists moves first, so that restore checks the floors of the version the app ends up with.
        var canResolvePackages = mode is V9UpgradeMode.UpdateProject && !projectChecks.HasAltinnProjectReferences();
        if (canResolvePackages)
            await pipeline.Run(project.CodelistsPackage().Requires(framework));
        var restore = canResolvePackages ? project.ResolveDependencies().Requires(framework) : null;
        if (restore is not null)
            await pipeline.Run(restore);

        var appMigrations = new AppMigrations(app, source);
        await pipeline.Run(
            TargetRules().Select(rule => rule.ReadOnly ? rule : rule.Requires(framework ?? sourceBlocker))
        );

        // Last, so it builds what every step left. A project file the upgrade could not move to v9 would build as v8,
        // and project references into a Studio checkout do not resolve from the upgrade's copy of the app.
        if (framework is not null && mode is V9UpgradeMode.UpdateProject)
        {
            var built = false;
            if (!skipBuildCheck)
                await pipeline.Run(
                    BuildRule(
                            app,
                            async ct =>
                            {
                                built = true;
                                return await BuildCheck.RunAsync(app.Root, app.ProjectFile, ct);
                            }
                        )
                        .Requires(framework)
                );
            // After the build, whose restore says which packages the app gets.
            await pipeline.Run(
                Migration
                    .Check(
                        "project.v8Packages",
                        "Packages built for v8",
                        _ => CheckV8Packages(app.ProjectFile, readRestoreResult: built),
                        cleanMessage: "No package is built for v8"
                    )
                    .Requires(framework)
            );
        }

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
            foreach (var rule in appMigrations.BeforeLayouts())
                yield return rule;
            foreach (var rule in new LayoutMigrations(app.Root, source.Scanner).Rules())
                yield return rule;
            foreach (var rule in appMigrations.AfterLayouts(project.RestoredApi, restore))
                yield return rule;
            yield return GeneratedTypeReferenceFinalizer.Rule(
                source.Scanner,
                filesOnly,
                ct => app.HydrateTarget(project.Restored, CSharpMigrations.ValidateV9Target, ct)
            );
        }
    }

    /// <summary>
    /// Lists the packages still built for v8, and says so when there was no restore to find the ones that come in
    /// through other packages.
    /// </summary>
    internal static MigrationResult CheckV8Packages(string projectFile, bool readRestoreResult)
    {
        var (result, readRestore) = V8PackageCheck.Check(projectFile, readRestoreResult);
        if (readRestore || result.Findings.Count > 0)
            return result;
        return new MigrationResult(
            findings:
            [
                UpgradeFinding.Skip(
                    "project.v8PackagesNotRestored",
                    $"No Altinn.App package in {Path.GetFileName(projectFile)} is on a v8 version. Run dotnet build "
                        + "and the upgrade again to check the packages that come in through other packages too."
                ),
            ]
        );
    }

    private static Migration BuildRule(
        UpgradeApp app,
        Func<CancellationToken, Task<(string Output, int ExitCode)>> build
    ) =>
        Migration.Define(
            "project.build",
            "Build",
            context => CheckBuild(app.Root, build, context.CancellationToken),
            cleanMessage: "The upgraded app builds"
        ) with
        {
            ReadOnly = true,
        };

    /// <summary>
    /// Builds the upgraded app and lists its build errors as manual work. An app that does not build is part of the
    /// manual follow-up: the errors usually come from the manual work the other steps reported.
    /// </summary>
    internal static async Task<MigrationResult> CheckBuild(
        string projectFolder,
        Func<CancellationToken, Task<(string Output, int ExitCode)>> build,
        CancellationToken cancellationToken
    )
    {
        var evidence = new[] { UpgradeEvidence.File(AppPaths.Project) };
        try
        {
            var (output, exitCode) = await build(cancellationToken);
            if (exitCode == 0)
                return new MigrationResult(
                    findings: [UpgradeFinding.Checked("project.builds", "The upgraded app builds", evidence)]
                );

            var errors = BuildCheck.FindErrors(output, projectFolder);
            if (errors.Count == 0)
                return new MigrationResult(
                    findings:
                    [
                        UpgradeFinding.Manual(
                            "project.buildFailed",
                            $"The upgraded app does not build yet: dotnet build exited with code {exitCode}. Run "
                                + "dotnet build to see why.",
                            evidence
                        ),
                    ]
                );

            var findings = new List<UpgradeFinding>
            {
                UpgradeFinding.Manual(
                    "project.buildFailed",
                    $"The upgraded app does not build yet: dotnet build reports {errors.Count} error(s). Fix them, "
                        + "then run dotnet build again.",
                    evidence
                ),
            };
            findings.AddRange(
                errors
                    .Take(BuildCheck.MaxListedErrors)
                    .Select(error => UpgradeFinding.Manual("project.buildError", error, evidence))
            );
            if (errors.Count > BuildCheck.MaxListedErrors)
                findings.Add(
                    UpgradeFinding.Manual(
                        "project.buildError",
                        $"... and {errors.Count - BuildCheck.MaxListedErrors} more. Run dotnet build to see them all.",
                        evidence
                    )
                );
            return new MigrationResult(findings: findings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "project.buildUnavailable",
                        $"Could not build the upgraded app ({UpgradeFinding.FormatException(ex)}). Run dotnet build "
                            + "to check it.",
                        evidence
                    ),
                ]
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
