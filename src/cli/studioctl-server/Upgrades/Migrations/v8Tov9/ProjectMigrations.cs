using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Dependency and framework prerequisites for the remainder of the upgrade.</summary>
internal sealed class ProjectMigrations(
    V8Tov9UpgradeOptions options,
    string projectFile,
    ProjectChecks.ProjectChecks projectChecks
)
{
    // Namespace the v9 app template imports globally. It holds the interfaces app code implements.
    private const string FeaturesNamespace = "Altinn.App.Core.Features";
    private const string MinimumPackageVersion = "9.0.0-preview.10";

    private readonly UpgradeEvidence _project = UpgradeEvidence.File(options.ProjectFile);
    private PackageTarget.Available? _selected;

    internal RestoredApi? RestoredApi { get; private set; }

    private UpgradeEvidence PackageConstraint(string? package = null, int? exitCode = null, string? source = null) =>
        _project with
        {
            PackageTarget = new PackageTargetLocation(
                options.TargetMajorVersion,
                MinimumPackageVersion,
                package,
                exitCode
            )
            {
                SourceVersion = source,
            },
        };

    internal Migration UneditableVersion(string version)
    {
        var finding = UpgradeFinding.Decision(
            "project.uneditableVersion",
            "project",
            "reviewPackageVersion",
            UpgradeSeverity.Manual,
            UpgradeDisposition.Blocked,
            [PackageConstraint(FormsAppLibrary.ApiPackageName, source: version)]
        );
        return Migration.Define("project.sourceVersion", _ => new MigrationResult(findings: [finding])) with
        {
            RequiredForApplication = true,
        };
    }

    internal Migration AssemblyName() =>
        Migration.Define(
            "project.assemblyName",
            context => AssemblyNameMigration.Migrate(options.ProjectFolder, projectFile, context.Edits)
        );

    internal Migration Framework() =>
        Migration.Define("project.framework", UpgradeProject) with
        {
            RequiredForApplication = true,
        };

    private async Task<MigrationResult> UpgradeProject(MigrationContext context)
    {
        AppTargetFrameworkMigration.Inspection inspection;
        try
        {
            inspection = AppTargetFrameworkMigration.Inspect(projectFile, options.TargetFramework, _project.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return Manual(
                "project.frameworkReadFailed",
                new FrameworkReadFailure(options.TargetFramework, FileFailure.From(ex))
            );
        }
        if (inspection.Plan is not { } framework)
            return inspection.Result;

        if (!options.ConvertPackageReferences && projectChecks.HasMixedAltinnReferences())
            return Manual("project.mixedReferences");
        if (!options.ConvertPackageReferences && projectChecks.HasConditionalAltinnProjectReferences())
            return Manual("project.conditionalReferences");
        if (
            !options.ConvertPackageReferences
            && projectChecks.IsTargetVersion()
            && projectChecks.HasAmbiguousPackageVersions()
        )
            return Manual("project.ambiguousVersions", constraint: PackageConstraint());
        if (
            !options.ConvertPackageReferences
            && projectChecks.HasUnsupportedInheritedPackageVersions(MinimumPackageVersion)
        )
            return Manual("project.inheritedVersions", constraint: PackageConstraint());
        if (options.ConvertPackageReferences && projectChecks.HasInheritedAltinnPackageReferences())
            return MigrationResult.Unavailable(
                UpgradeFinding.Failed("project.inheritedReferences", subject: _project.Path, evidence: [_project])
            );

        // Finish preparation before mutating the in-memory project. Each operation then changes
        // both framework and dependencies together and writes the project once.
        options.CancellationToken.ThrowIfCancellationRequested();
        string? sourceRoot = null;
        if (options.ConvertPackageReferences)
        {
            if (string.IsNullOrWhiteSpace(options.StudioRoot))
                return Failure("project.studioRootRequired");
            sourceRoot = Path.GetFullPath(options.StudioRoot);
            if (!Directory.Exists(Path.Combine(sourceRoot, "src", "App")))
                return Failure("project.studioRootMissingApp", new StudioSourcePath(sourceRoot));
            if (!IsSubPathOf(sourceRoot, options.OriginalProjectFolder ?? options.ProjectFolder))
                return Failure("project.outsideStudioRoot");
        }
        else if (!projectChecks.HasAltinnProjectReferences())
        {
            var target = await V9PackageVersionResolver.ResolveLatestTargetVersion(
                options.ProjectFolder,
                options.TargetMajorVersion,
                MinimumPackageVersion,
                options.CancellationToken
            );
            if (target is not PackageTarget.Available available)
                return TargetUnavailable(target);
            _selected = available;
            options.Report.Library = options.Report.Library with { Selected = available.Version };
        }

        var log = new MigrationLog();
        var rewriter = new ProjectFileRewriter(
            projectFile,
            targetVersion: _selected?.Version.Value ?? MinimumPackageVersion,
            targetFramework: framework.TargetFramework,
            edits: context.Edits
        );
        if (sourceRoot is not null)
        {
            var missing = await rewriter.ConvertToProjectReferences(
                sourceRoot,
                options.OriginalProjectFolder is { } original ? Path.Combine(original, options.ProjectFile) : null,
                options.CancellationToken
            );
            if (missing is not null)
                return Failure(
                    "project.sourceProjectMissing",
                    new StudioSourcePath(missing.ProjectPath),
                    missing.PackageId
                );
            log.Add(
                UpgradeFinding.Changed(
                    "project.sourceReferences",
                    new StudioSourcePath(sourceRoot),
                    evidence: [_project]
                )
            );
        }
        else if (_selected is not null)
        {
            var changes = await rewriter.Upgrade(preserveNewerPackageVersions: true, options.CancellationToken);
            var packages = new AppPackageTarget(_selected.Version.Value, framework.TargetFramework, changes);
            log.Add(
                changes.Count > 0
                    ? UpgradeFinding.Changed("project.packageFloor", packages, evidence: [_project])
                    : UpgradeFinding.Checked("project.packageFloor", packages, evidence: [_project])
            );
        }
        else
            await rewriter.SetTargetFramework(options.CancellationToken);

        var targetFramework = new FrameworkTarget(framework.CurrentFramework, framework.TargetFramework);
        log.Add(
            string.Equals(framework.CurrentFramework, framework.TargetFramework, StringComparison.OrdinalIgnoreCase)
                ? UpgradeFinding.Skip("project.frameworkCurrent", targetFramework, evidence: [_project])
                : UpgradeFinding.Changed("project.frameworkMoved", targetFramework, evidence: [_project])
        );
        return log.Result;
    }

    private MigrationResult Manual(string code, UpgradeDetail? detail = null, UpgradeEvidence? constraint = null) =>
        new(findings: [UpgradeFinding.Manual(code, detail, _project.Path, [constraint ?? _project])]);

    private MigrationResult Failure(string code, UpgradeDetail? detail = null, string? subject = null) =>
        new(findings: [UpgradeFinding.Failed(code, detail, subject ?? _project.Path, [_project])]);

    private MigrationResult TargetUnavailable(PackageTarget target)
    {
        var failure = target as PackageTarget.SearchFailed;
        var finding = UpgradeFinding.Decision(
            failure is null ? "project.noCompatibleTarget" : "project.packageSearchFailed",
            "project",
            "checkPackageSources",
            UpgradeSeverity.Error,
            UpgradeDisposition.Failed,
            [PackageConstraint(failure?.PackageId, failure?.ExitCode)]
        ) with
        {
            Detail = failure is null ? null : new PackageSearchDiagnostic(failure.Diagnostic),
        };
        return MigrationResult.Unavailable(finding);
    }

    internal IEnumerable<Migration> References()
    {
        if (!options.SkipCsprojUpgrade)
        {
            var projectFolder = options.ProjectFolder;
            var targetFramework = AppTargetFrameworkMigration.BaseFramework(options.TargetFramework);
            yield return Migration.Define(
                "project.dockerfile",
                context => DockerfileMigration.Migrate(projectFolder, targetFramework, context.Edits)
            );
            yield return Migration.RunTool(
                "project.dependentProjects",
                context => DependentProjectsMigration.Migrate(projectFolder, projectFile, context.Edits)
            );
        }
        yield return RemovePackage("project.swashbuckle", "Swashbuckle.AspNetCore");
        yield return RemovePackage("project.loggingDebug", "Microsoft.Extensions.Logging.Debug");
        yield return Migration.Define(
            "project.implicitUsings",
            async context =>
            {
                var log = new MigrationLog();
                var rewriter = new ProjectFileRewriter(projectFile, edits: context.Edits);
                var change = await rewriter.EnableImplicitUsings(FeaturesNamespace);
                if (!change.Any)
                    log.Add(
                        UpgradeFinding.Skip("project.usingsCurrent", subject: FeaturesNamespace, evidence: [_project])
                    );
                if (change.EnabledImplicitUsings)
                    log.Add(UpgradeFinding.Changed("project.implicitUsingsEnabled", evidence: [_project]));
                foreach (var ns in change.AddedNamespaces)
                    log.Add(UpgradeFinding.Changed("project.globalUsingAdded", subject: ns, evidence: [_project]));
                return log.Result;
            }
        );
    }

    private Migration RemovePackage(string id, string package) =>
        Migration.Define(
            id,
            async context =>
            {
                var rewriter = new ProjectFileRewriter(projectFile, edits: context.Edits);
                return await rewriter.RemovePackageReference(package)
                    ? new MigrationResult(
                        findings:
                        [
                            UpgradeFinding.Changed("project.packageRemoved", subject: package, evidence: [_project]),
                        ]
                    )
                    : new MigrationResult();
            }
        );

    internal Migration ResolveDependencies() =>
        Migration.RunTool(
            "project.dependencies",
            async context =>
            {
                var target = _selected ?? throw new InvalidOperationException("Expected a selected package target.");
                var resolution = await new NuGetDowngradeResolver(target).ResolveAsync(
                    options.ProjectFolder,
                    projectFile,
                    context.CancellationToken,
                    context.Edits
                );
                RestoredApi = resolution.Api;
                options.Report.Library = options.Report.Library with { Restored = RestoredApi?.Version };
                return resolution.Result;
            }
        );

    private static bool IsSubPathOf(string parentPath, string childPath)
    {
        var relative = Path.GetRelativePath(parentPath, childPath);
        return relative == "."
            || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }
}
