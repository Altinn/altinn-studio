using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Dependency and framework prerequisites for the remainder of the upgrade.</summary>
internal sealed class ProjectMigrations(CheckoutPaths paths, ProjectChecks projectChecks, V9UpgradeMode mode)
{
    // Namespace the v9 app template imports globally. It holds the interfaces app code implements.
    private const string FeaturesNamespace = "Altinn.App.Core.Features";
    private const string TargetFramework = "net11.0";
    private const int TargetMajorVersion = 9;
    private const string MinimumPackageVersion = "9.0.0-preview.10";

    private readonly UpgradeEvidence _project = UpgradeEvidence.File(AppPaths.Project);
    private readonly string _projectFile = Path.Combine(paths.Workspace, AppPaths.Project);
    private PackageTarget.Available? _selected;

    internal UpgradeLibrary Library => new(projectChecks.DeclaredLibrary, _selected?.Version, RestoredApi?.Version);

    internal RestoredApi? RestoredApi { get; private set; }

    private UpgradeEvidence PackageConstraint(string? package = null, int? exitCode = null, string? source = null) =>
        _project with
        {
            PackageTarget = new PackageTargetLocation(TargetMajorVersion, MinimumPackageVersion, package, exitCode)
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
            context => AssemblyNameMigration.Plan(paths.Workspace, _projectFile, context.CancellationToken)
        );

    internal Migration Framework() =>
        Migration.Define("project.framework", UpgradeProject) with
        {
            RequiredForApplication = true,
        };

    private MigrationResult? ValidateReferences()
    {
        if (mode is V9UpgradeMode.UseStudioProjects)
            return projectChecks.HasInheritedAltinnPackageReferences()
                ? MigrationResult.Unavailable(
                    UpgradeFinding.Failed("project.inheritedReferences", subject: _project.Path, evidence: [_project])
                )
                : null;

        if (projectChecks.HasMixedAltinnReferences())
            return Manual("project.mixedReferences");
        if (projectChecks.HasConditionalAltinnProjectReferences())
            return Manual("project.conditionalReferences");
        if (projectChecks.IsTargetVersion() && projectChecks.HasAmbiguousPackageVersions())
            return Manual("project.ambiguousVersions", constraint: PackageConstraint());
        if (projectChecks.HasUnsupportedInheritedPackageVersions(MinimumPackageVersion))
            return Manual("project.inheritedVersions", constraint: PackageConstraint());
        return null;
    }

    private async Task<MigrationResult> UpgradeProject(MigrationContext context)
    {
        AppTargetFrameworkMigration.Inspection inspection;
        try
        {
            inspection = AppTargetFrameworkMigration.Inspect(_projectFile, TargetFramework, _project.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return Manual(
                "project.frameworkReadFailed",
                new FrameworkReadFailure(TargetFramework, FileFailure.From(ex))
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
                return Failure("project.studioRootRequired");
            sourceRoot = Path.GetFullPath(studio.Root);
            if (!Directory.Exists(Path.Combine(sourceRoot, "src", "App")))
                return Failure("project.studioRootMissingApp", new StudioSourcePath(sourceRoot));
            if (!IsSubPathOf(sourceRoot, paths.Source))
                return Failure("project.outsideStudioRoot");
        }
        else if (!projectChecks.HasAltinnProjectReferences())
        {
            var target = await V9PackageVersionResolver.ResolveLatestTargetVersion(
                paths.Workspace,
                TargetMajorVersion,
                MinimumPackageVersion,
                context.CancellationToken
            );
            if (target is not PackageTarget.Available available)
                return TargetUnavailable(target);
            _selected = available;
        }

        var builder = new MigrationResultBuilder();
        var rewriter = new ProjectFileRewriter(_projectFile);
        if (sourceRoot is not null)
        {
            var missing = rewriter.ConvertToProjectReferences(
                sourceRoot,
                framework.TargetFramework,
                Path.Combine(paths.Source, AppPaths.Project)
            );
            if (missing is not null)
                return Failure(
                    "project.sourceProjectMissing",
                    new StudioSourcePath(missing.ProjectPath),
                    missing.PackageId
                );
            builder.Findings.Add(
                UpgradeFinding.Changed(
                    "project.sourceReferences",
                    new StudioSourcePath(sourceRoot),
                    evidence: [_project]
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
            var packages = new AppPackageTarget(_selected.Version.Value, framework.TargetFramework, changes);
            builder.Findings.Add(
                changes.Count > 0
                    ? UpgradeFinding.Changed("project.packageFloor", packages, evidence: [_project])
                    : UpgradeFinding.Checked("project.packageFloor", packages, evidence: [_project])
            );
        }
        else
            rewriter.SetTargetFramework(framework.TargetFramework);

        builder.Edits.AddRange(rewriter.PlanEdits(context.CancellationToken));
        var targetFramework = new FrameworkTarget(framework.CurrentFramework, framework.TargetFramework);
        builder.Findings.Add(
            string.Equals(framework.CurrentFramework, framework.TargetFramework, StringComparison.OrdinalIgnoreCase)
                ? UpgradeFinding.Skip("project.frameworkCurrent", targetFramework, evidence: [_project])
                : UpgradeFinding.Changed("project.frameworkMoved", targetFramework, evidence: [_project])
        );
        return builder.Build();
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
        if (mode is not V9UpgradeMode.FilesOnly)
        {
            var projectFolder = paths.Workspace;
            var targetFramework = AppTargetFrameworkMigration.BaseFramework(TargetFramework);
            yield return Migration.Define(
                "project.dockerfile",
                context => DockerfileMigration.Plan(projectFolder, targetFramework, context.CancellationToken)
            );
            yield return Migration.RunTool(
                "project.dependentProjects",
                (_, writer) => DependentProjectsMigration.Migrate(projectFolder, _projectFile, writer)
            );
        }
        yield return RemovePackage("project.swashbuckle", "Swashbuckle.AspNetCore");
        yield return RemovePackage("project.loggingDebug", "Microsoft.Extensions.Logging.Debug");
        yield return Migration.Define(
            "project.implicitUsings",
            context =>
            {
                var builder = new MigrationResultBuilder();
                var rewriter = new ProjectFileRewriter(_projectFile);
                var change = rewriter.EnableImplicitUsings(FeaturesNamespace);
                builder.Edits.AddRange(rewriter.PlanEdits(context.CancellationToken));
                if (!change.Any)
                    builder.Findings.Add(
                        UpgradeFinding.Skip("project.usingsCurrent", subject: FeaturesNamespace, evidence: [_project])
                    );
                if (change.EnabledImplicitUsings)
                    builder.Findings.Add(UpgradeFinding.Changed("project.implicitUsingsEnabled", evidence: [_project]));
                foreach (var ns in change.AddedNamespaces)
                    builder.Findings.Add(
                        UpgradeFinding.Changed("project.globalUsingAdded", subject: ns, evidence: [_project])
                    );
                return builder.Build();
            }
        );
    }

    private Migration RemovePackage(string id, string package) =>
        Migration.Define(
            id,
            context =>
            {
                var rewriter = new ProjectFileRewriter(_projectFile);
                if (!rewriter.RemovePackageReference(package))
                    return new MigrationResult();

                return new MigrationResult(
                    findings:
                    [
                        UpgradeFinding.Changed("project.packageRemoved", subject: package, evidence: [_project]),
                    ],
                    edits: rewriter.PlanEdits(context.CancellationToken)
                );
            }
        );

    internal Migration ResolveDependencies() =>
        Migration.RunTool(
            "project.dependencies",
            async (context, writer) =>
            {
                var target = _selected ?? throw new InvalidOperationException("Expected a selected package target.");
                var resolution = await new NuGetDowngradeResolver(target).ResolveAsync(
                    paths.Workspace,
                    _projectFile,
                    writer,
                    context.CancellationToken
                );
                RestoredApi = resolution.Api;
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
