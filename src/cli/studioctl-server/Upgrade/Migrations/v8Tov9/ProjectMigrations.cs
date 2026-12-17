using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Dependency and framework prerequisites for the remainder of the upgrade.</summary>
internal sealed class ProjectMigrations(UpgradeApp app, ProjectChecks projectChecks, V9UpgradeMode mode)
{
    // Namespace the v9 app template imports globally. It holds the interfaces app code implements.
    private const string FeaturesNamespace = "Altinn.App.Core.Features";
    private const string TargetFramework = "net11.0";
    private const int TargetMajorVersion = 9;
    private const string MinimumPackageVersion = "9.0.0-preview.18";

    private readonly UpgradeEvidence _project = UpgradeEvidence.File(AppPaths.Project);
    private PackageTarget.Available? _selected;
    private Task<PackageTarget>? _prefetchedTarget;

    internal SemanticVersion? SelectedVersion => _selected?.Version;

    internal RestoredApi? RestoredApi { get; private set; }

    internal bool Restored { get; private set; }

    internal Task<PackageTarget> PrefetchPackageTarget(CancellationToken token) =>
        _prefetchedTarget ??= V9PackageVersionResolver.Resolve(
            app.Root,
            TargetMajorVersion,
            MinimumPackageVersion,
            projectChecks.ReferencesFiksClient(),
            token
        );

    internal Migration UneditableVersion()
    {
        var finding = UpgradeFinding.Manual(
            "project.uneditableVersion",
            "Review the shared package version. Use explicit v8 versions on the app project references or update the dependencies manually.",
            [_project]
        );
        return Migration.Define(
            "project.sourceVersion",
            "Source package version",
            _ => new MigrationResult(findings: [finding])
        ) with
        {
            RequiredForApplication = true,
        };
    }

    internal Migration AssemblyName() =>
        Migration.Define(
            "project.assemblyName",
            "Assembly name",
            context => AssemblyNameMigration.Plan(app.Root, app.ProjectFile, context.CancellationToken)
        );

    internal Migration Framework() =>
        Migration.Define("project.framework", "Project file", UpgradeProject) with
        {
            RequiredForApplication = true,
        };

    private MigrationResult? ValidateReferences()
    {
        if (mode is V9UpgradeMode.UseStudioProjects)
            return projectChecks.HasInheritedAltinnPackageReferences()
                ? MigrationResult.Unavailable(
                    UpgradeFinding.Failed(
                        "project.inheritedReferences",
                        "Altinn.App package references remain in imported properties. Convert those references manually before targeting the source libraries' framework.",
                        [_project]
                    )
                )
                : null;

        if (projectChecks.HasMixedAltinnReferences())
            return Manual(
                "project.mixedReferences",
                "The app declares both Altinn.App package and project references. Select one dependency source and check its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects."
            );
        if (projectChecks.HasConditionalAltinnProjectReferences())
            return Manual(
                "project.conditionalReferences",
                "The app selects Altinn.App source references conditionally. Check the active dependency source and its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects."
            );
        if (projectChecks.IsTargetVersion() && projectChecks.HasAmbiguousPackageVersions())
            return Manual(
                "project.ambiguousVersions",
                $"The app uses floating or ranged Altinn.App v9 versions. Select compatible exact versions at least {MinimumPackageVersion} manually before updating its target framework, Dockerfile, and dependent projects."
            );
        if (projectChecks.HasUnsupportedInheritedPackageVersions(MinimumPackageVersion))
            return Manual(
                "project.inheritedVersions",
                $"Altinn.App references in Directory.Build.props have incompatible or unknown versions, or are pull request builds (.Experimental). Set the released packages at compatible exact v9 versions at least {MinimumPackageVersion} there manually before updating the app's target framework, Dockerfile, and dependent projects."
            );
        return null;
    }

    private async Task<MigrationResult> UpgradeProject(MigrationContext context)
    {
        AppTargetFrameworkMigration.Inspection inspection;
        try
        {
            inspection = AppTargetFrameworkMigration.Inspect(app.ProjectFile, TargetFramework, _project.Path, app.Root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return Manual(
                "project.frameworkReadFailed",
                $"Could not read the app's target framework: {UpgradeFinding.FormatException(ex)}. Set one explicit, unconditional TargetFramework to {TargetFramework} manually before updating its packages, Dockerfile, and dependent projects."
            );
        }
        if (inspection.Plan is not { } framework)
            return inspection.Result;

        if (ValidateReferences() is { } problem)
            return problem;

        // Resolve the package target before planning the combined framework and dependency edit.
        context.CancellationToken.ThrowIfCancellationRequested();
        string? sourceRoot = null;
        if (mode is V9UpgradeMode.UseStudioProjects studio)
        {
            if (string.IsNullOrWhiteSpace(studio.Root))
                return Failure(
                    "project.studioRootRequired",
                    "studioRoot is required when convertPackageReferences is enabled"
                );
            sourceRoot = Path.GetFullPath(studio.Root);
            if (!Directory.Exists(Path.Combine(sourceRoot, "src", "App")))
                return Failure("project.studioRootMissingApp", $"studioRoot does not contain src/App: {sourceRoot}");
            if (!IsSubPathOf(sourceRoot, app.Paths.Source))
                return Failure(
                    "project.outsideStudioRoot",
                    "convertPackageReferences is only valid for apps inside the Altinn Studio repo root"
                );
        }
        else if (!projectChecks.HasAltinnProjectReferences())
        {
            var target = await (
                _prefetchedTarget
                ?? V9PackageVersionResolver.Resolve(
                    app.Root,
                    TargetMajorVersion,
                    MinimumPackageVersion,
                    projectChecks.ReferencesFiksClient(),
                    context.CancellationToken
                )
            );
            if (target is not PackageTarget.Available available)
                return TargetUnavailable(target);
            _selected = available;
        }

        var builder = new MigrationResultBuilder();
        var rewriter = new ProjectFileRewriter(app.ProjectFile);
        if (
            (sourceRoot is not null || _selected is not null)
            && rewriter.PullRequestBuildsOverlappingReleasedReferences() is { Count: > 0 } overlapping
        )
            return Manual(
                "project.pullRequestBuildOverlaps",
                $"{string.Join(", ", overlapping)} can apply together with a reference to the released package. "
                    + "The upgrade moves a pull request build to the released package, or to the project that "
                    + "replaces it, and the two would then be one reference twice. Remove one of them, or set "
                    + "conditions that cannot hold at once, and run the upgrade again."
            );

        if (sourceRoot is not null)
        {
            var missing = rewriter.ConvertToProjectReferences(
                sourceRoot,
                framework.TargetFramework,
                Path.Combine(app.Paths.Source, AppPaths.Project)
            );
            if (missing is not null)
                return Failure(
                    "project.sourceProjectMissing",
                    $"Project file not found: {missing.ProjectPath}. Cannot convert {missing.PackageId} safely."
                );
            if (rewriter.LeftOutMetadata.Count > 0)
                builder.Findings.Add(
                    UpgradeFinding.Warning(
                        "project.sourceReferenceMetadataLeftOut",
                        $"Left out {string.Join(", ", rewriter.LeftOutMetadata)}: the project reference that took "
                            + "the place of both package references sets that to another value. Set it there if the "
                            + "app needs it.",
                        [_project]
                    )
                );
            builder.Findings.Add(
                UpgradeFinding.Changed(
                    "project.sourceReferences",
                    $"Altinn.App package references replaced with project references into {sourceRoot}",
                    [_project]
                )
            );
        }
        else if (_selected is not null)
        {
            var changes = rewriter.Upgrade(
                _selected.Version.Value,
                framework.TargetFramework,
                preserveNewerPackageVersions: true
            );
            builder.Findings.AddRange(PullRequestBuildFindings(rewriter.PullRequestBuilds, _selected.Version));
            var floorMessage =
                $"Altinn.App packages are at least {_selected.Version.Value}, target framework {framework.TargetFramework}";
            builder.Findings.Add(
                changes.Count > 0
                    ? UpgradeFinding.Changed("project.packageFloor", floorMessage, [_project])
                    : UpgradeFinding.Checked("project.packageFloor", floorMessage, [_project])
            );
        }
        else
            rewriter.SetTargetFramework(framework.TargetFramework);

        builder.Edits.AddRange(rewriter.PlanEdits(context.CancellationToken));
        builder.Findings.Add(
            string.Equals(framework.CurrentFramework, framework.TargetFramework, StringComparison.OrdinalIgnoreCase)
                ? UpgradeFinding.Skip(
                    "project.frameworkCurrent",
                    $"Already targets {framework.CurrentFramework}",
                    [_project]
                )
                : UpgradeFinding.Changed(
                    "project.frameworkMoved",
                    $"Target framework moved from {framework.CurrentFramework} to {framework.TargetFramework}",
                    [_project]
                )
        );
        return builder.Build();
    }

    private IEnumerable<UpgradeFinding> PullRequestBuildFindings(
        IReadOnlyList<ProjectFileRewriter.PullRequestBuild> builds,
        SemanticVersion target
    )
    {
        foreach (var build in builds)
        {
            var name = ProjectFileRewriter.AppPackageName(build.Package);
            var releasedVersion = build.ReleasedVersion ?? target.Value;
            var releasedPin = SemanticVersion.TryParse(releasedVersion, out var pinned) ? pinned : target;
            var after = SemanticVersion.TryParse(build.Version ?? "", out var version) && version > releasedPin;
            var text = after
                ? $"{build.Package} {build.Version} is a pull request build of a version after {releasedVersion}. "
                    + $"Replaced it with the released {name} {releasedVersion}, which does not have that pull "
                    + "request's changes. Set a release that has them, if the app needs them."
                : $"{build.Package} {build.Version} is a pull request build. Replaced it with the released "
                    + $"{name} {releasedVersion}, which has that pull request's changes only if it was merged "
                    + "before that release.";
            if (build.LeftOut.Count > 0)
                text +=
                    $" Its {string.Join(", ", build.LeftOut)} was left out, as the {name} reference sets that "
                    + "to another value. Set it there if the app needs it.";
            yield return UpgradeFinding.Warning("project.pullRequestBuildReplaced", text, [_project]);
        }
    }

    private MigrationResult Manual(string code, string message) =>
        new(findings: [UpgradeFinding.Manual(code, message, [_project])]);

    private MigrationResult Failure(string code, string message) =>
        new(findings: [UpgradeFinding.Failed(code, message, [_project])]);

    private MigrationResult TargetUnavailable(PackageTarget target)
    {
        var finding = target switch
        {
            PackageTarget.SearchFailed failure => UpgradeFinding.Failed(
                "project.packageSearchFailed",
                $"dotnet package search failed for {failure.PackageId} with exit code {failure.ExitCode}: {failure.Diagnostic}",
                [_project]
            ),
            PackageTarget.NoCompatibleVersion { IncludesFiksClient: true } => UpgradeFinding.Failed(
                "project.noCompatibleTarget",
                $"Could not find a common Altinn.App.Api/Altinn.App.Core/Altinn.App.Clients.Fiks version with major version {TargetMajorVersion} "
                    + $"at least {MinimumPackageVersion} in the configured NuGet package sources.",
                [_project]
            ),
            _ => UpgradeFinding.Failed(
                "project.noCompatibleTarget",
                $"Could not find a common Altinn.App.Api/Altinn.App.Core version with major version {TargetMajorVersion} "
                    + $"at least {MinimumPackageVersion} in the configured NuGet package sources.",
                [_project]
            ),
        };
        return MigrationResult.Unavailable(finding);
    }

    internal IEnumerable<Migration> References()
    {
        if (mode is not V9UpgradeMode.FilesOnly)
        {
            var targetFramework = AppTargetFrameworkMigration.BaseFramework(TargetFramework);
            yield return Migration.Define(
                "project.dockerfile",
                "Dockerfile",
                context => DockerfileMigration.Plan(context, targetFramework)
            );
            yield return Migration.Define(
                "project.dependentProjects",
                "Dependent projects",
                context => DependentProjectsMigration.Migrate(app.Root, app.ProjectFile, context.Flush)
            ) with
            {
                AllowsIntermediateWrites = true,
            };
        }
        yield return RemovePackage("project.swashbuckle", "Swashbuckle package", "Swashbuckle.AspNetCore");
        yield return RemovePackage(
            "project.loggingDebug",
            "Logging.Debug package",
            "Microsoft.Extensions.Logging.Debug"
        );
        yield return Migration.Define(
            "project.implicitUsings",
            "Implicit usings",
            context =>
            {
                var builder = new MigrationResultBuilder();
                var rewriter = new ProjectFileRewriter(app.ProjectFile);
                var change = rewriter.EnableImplicitUsings(FeaturesNamespace);
                builder.Edits.AddRange(rewriter.PlanEdits(context.CancellationToken));
                if (!change.Any)
                    builder.Findings.Add(
                        UpgradeFinding.Skip(
                            "project.usingsCurrent",
                            $"Implicit usings already enabled with {FeaturesNamespace} as a global using",
                            [_project]
                        )
                    );
                if (change.EnabledImplicitUsings)
                    builder.Findings.Add(
                        UpgradeFinding.Changed(
                            "project.implicitUsingsEnabled",
                            "ImplicitUsings enabled in the project file",
                            [_project]
                        )
                    );
                foreach (var ns in change.AddedNamespaces)
                    builder.Findings.Add(
                        UpgradeFinding.Changed("project.globalUsingAdded", $"{ns} added as a global using", [_project])
                    );
                return builder.Build();
            }
        );
    }

    private Migration RemovePackage(string id, string name, string package) =>
        Migration.Define(
            id,
            name,
            context =>
            {
                var rewriter = new ProjectFileRewriter(app.ProjectFile);
                if (!rewriter.RemovePackageReference(package))
                    return new MigrationResult();

                return new MigrationResult(
                    findings:
                    [
                        UpgradeFinding.Changed(
                            "project.packageRemoved",
                            $"{package} package reference removed",
                            [_project]
                        ),
                    ],
                    edits: rewriter.PlanEdits(context.CancellationToken)
                );
            },
            cleanMessage: $"No {package} package reference"
        );

    internal Migration CodelistsPackage() =>
        Migration.Define(
            "project.codelists",
            "Altinn.Codelists package",
            context =>
                CodelistsPackageMigration.Migrate(
                    app.ProjectFile,
                    TargetMajorVersion,
                    packageId =>
                        V9PackageVersionResolver.SearchPackageVersions(packageId, app.Root, context.CancellationToken),
                    context.CancellationToken
                ),
            cleanMessage: $"No {CodelistsPackageMigration.PackageId} reference older than v{TargetMajorVersion}"
        );

    internal Migration ResolveDependencies() =>
        Migration.Define(
            "project.dependencies",
            "NuGet downgrades",
            async context =>
            {
                var target = _selected ?? throw new InvalidOperationException("Expected a selected package target.");
                var resolution = await new NuGetDowngradeResolver(target).Resolve(
                    app.Root,
                    app.ProjectFile,
                    context.Flush,
                    context.RecordExternalWrite,
                    context.CancellationToken
                );
                RestoredApi = resolution.Api;
                Restored = resolution.Restored;
                return resolution.Result;
            },
            cleanMessage: "No package downgrades against the v9 dependency floors"
        ) with
        {
            AllowsIntermediateWrites = true,
        };

    private static bool IsSubPathOf(string parentPath, string childPath)
    {
        var relative = Path.GetRelativePath(parentPath, childPath);
        return relative == "."
            || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }
}
