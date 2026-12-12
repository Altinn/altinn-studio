using Altinn.Studio.StudioctlServer.Upgrades.Migrations.ProjectFile;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>Dependency and framework prerequisites for the remainder of the upgrade.</summary>
internal sealed class ProjectMigrations(
    V8Tov9UpgradeOptions options,
    string projectFile,
    ProjectChecks.ProjectChecks projectChecks
)
{
    // Namespace the v9 app template imports globally; it holds the interfaces app code implements.
    private const string FeaturesNamespace = "Altinn.App.Core.Features";

    private const string MinimumPackageVersion = "9.0.0-preview.10";

    internal Migration UneditableVersion(string version)
    {
        var evidence = new UpgradeEvidence(options.ProjectFile, 0, "")
        {
            PackageTarget = new PackageTargetLocation(
                options.TargetMajorVersion,
                MinimumPackageVersion,
                "Altinn.App.Api",
                null
            )
            {
                SourceVersion = version,
            },
        };
        var finding = UpgradeFinding.Decision(
            "project.uneditableVersion",
            "project",
            "reviewPackageVersion",
            UpgradeSeverity.Manual,
            UpgradeDisposition.Blocked,
            [evidence]
        );
        return Migration.Define(
            "project.sourceVersion",
            "Source package version",
            "No changes",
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
            "No changes",
            async context =>
            {
                var log = new MigrationLog();
                await AssemblyNameMigration.Migrate(options.ProjectFolder, projectFile, context.Edits, log);
                return log.Result;
            }
        );

    internal Migration Framework() =>
        Migration.Define("project.framework", "Project file", "No changes", UpgradeProject) with
        {
            RequiredForApplication = true,
        };

    private async ValueTask<MigrationResult> UpgradeProject(MigrationContext context)
    {
        var log = new MigrationLog();

        AppTargetFrameworkMigration.Plan? frameworkPlan;
        try
        {
            var inspection = AppTargetFrameworkMigration.Inspect(projectFile, options.TargetFramework);
            foreach (var message in inspection.Result.Messages)
                log.Message(message.Status, message.Text);
            frameworkPlan = inspection.Plan;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            log.Todo(
                $"Could not read the app's target framework: {FileAccessDiagnostics.Describe(ex)}. Set one explicit, unconditional TargetFramework to {options.TargetFramework} manually before updating its packages, Dockerfile, and dependent projects."
            );
            return log.Result;
        }
        if (frameworkPlan is null)
            return log.Result;

        if (!options.ConvertPackageReferences && projectChecks.HasMixedAltinnReferences())
        {
            log.Todo(
                "The app declares both Altinn.App package and project references. Select one dependency source and check its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects."
            );
            return log.Result;
        }

        if (!options.ConvertPackageReferences && projectChecks.HasConditionalAltinnProjectReferences())
        {
            log.Todo(
                "The app selects Altinn.App source references conditionally. Check the active dependency source and its framework compatibility manually before updating the target framework, Dockerfile, and dependent projects."
            );
            return log.Result;
        }

        if (
            !options.ConvertPackageReferences
            && projectChecks.IsTargetVersion()
            && projectChecks.HasAmbiguousPackageVersions()
        )
        {
            log.Todo(
                $"The app uses floating or ranged Altinn.App v9 versions. Select compatible exact versions at least {MinimumPackageVersion} manually before updating its target framework, Dockerfile, and dependent projects."
            );
            return log.Result;
        }

        if (
            !options.ConvertPackageReferences
            && projectChecks.HasUnsupportedInheritedPackageVersions(MinimumPackageVersion)
        )
        {
            log.Todo(
                $"Altinn.App references in Directory.Build.props have incompatible or unknown versions. Set compatible exact v9 versions at least {MinimumPackageVersion} there manually before updating the app's target framework, Dockerfile, and dependent projects."
            );
            return log.Result;
        }

        if (options.ConvertPackageReferences && projectChecks.HasInheritedAltinnPackageReferences())
        {
            return MigrationResult.Unavailable(
                "Altinn.App package references remain in imported properties. Convert those references manually before targeting the source libraries' framework."
            );
        }

        // Finish preparation before mutating the in-memory project. Each operation then changes
        // both framework and dependencies together and writes the project once.
        options.CancellationToken.ThrowIfCancellationRequested();
        string? sourceRoot = null;
        string? targetVersion = null;
        if (options.ConvertPackageReferences)
            sourceRoot = ValidateConversionRoot(
                options.OriginalProjectFolder ?? options.ProjectFolder,
                options.StudioRoot
            );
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
            targetVersion = available.Version;
        }

        var rewriter = new ProjectFileRewriter(
            projectFile,
            targetVersion: targetVersion ?? MinimumPackageVersion,
            targetFramework: frameworkPlan.TargetFramework,
            edits: context.Edits
        );
        if (sourceRoot is not null)
        {
            await rewriter.ConvertToProjectReferences(
                sourceRoot,
                options.OriginalProjectFolder is { } original ? Path.Combine(original, options.ProjectFile) : null,
                options.CancellationToken
            );
            log.Ok($"Altinn.App package references replaced with project references into {sourceRoot}");
        }
        else if (targetVersion is not null)
        {
            await rewriter.Upgrade(preserveNewerPackageVersions: true, options.CancellationToken);
            log.Ok(
                $"Altinn.App packages are at least {targetVersion}, target framework {frameworkPlan.TargetFramework}"
            );
        }
        else
            await rewriter.SetTargetFramework(options.CancellationToken);

        if (
            string.Equals(
                frameworkPlan.CurrentFramework,
                frameworkPlan.TargetFramework,
                StringComparison.OrdinalIgnoreCase
            )
        )
            log.Skip($"Already targets {frameworkPlan.CurrentFramework}");
        else
            log.Ok($"Target framework moved from {frameworkPlan.CurrentFramework} to {frameworkPlan.TargetFramework}");

        return log.Result;
    }

    private MigrationResult TargetUnavailable(PackageTarget target)
    {
        // Keep the original tool diagnostic for the interactive step. Only the typed, allowlisted
        // cause belongs in the durable report.
        var failure = target as PackageTarget.SearchFailed;
        var message = failure is null
            ? $"Could not find a common Altinn.App.Api/Altinn.App.Core version with major version {options.TargetMajorVersion} "
                + $"at least {MinimumPackageVersion} in the configured NuGet package sources."
            : $"dotnet package search failed for {failure.PackageId} with exit code {failure.ExitCode}: {failure.Diagnostic}";
        var evidence = new UpgradeEvidence(options.ProjectFile, 0, "")
        {
            PackageTarget = new PackageTargetLocation(
                options.TargetMajorVersion,
                MinimumPackageVersion,
                failure?.PackageId,
                failure?.ExitCode
            ),
        };
        var finding = UpgradeFinding.Decision(
            failure is null ? "project.noCompatibleTarget" : "project.packageSearchFailed",
            "project",
            "checkPackageSources",
            UpgradeSeverity.Error,
            UpgradeDisposition.Failed,
            [evidence]
        );
        return MigrationResult.Unavailable(message, finding);
    }

    internal IEnumerable<Migration> References()
    {
        if (!options.SkipCsprojUpgrade)
        {
            var projectFolder = options.ProjectFolder;
            var targetFramework = AppTargetFrameworkMigration.BaseFramework(options.TargetFramework);
            yield return Migration.Define(
                "project.dockerfile",
                "Dockerfile",
                "No changes",
                async context =>
                {
                    var log = new MigrationLog();
                    await DockerfileMigration.Migrate(projectFolder, targetFramework, context.Edits, log);
                    return log.Result;
                }
            );
            yield return Migration.Define(
                "project.dependentProjects",
                "Dependent projects",
                "No changes",
                async context =>
                {
                    var log = new MigrationLog();
                    await DependentProjectsMigration.Migrate(projectFolder, projectFile, context.Edits, log);
                    return log.Result;
                }
            );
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
            "No changes",
            async context =>
            {
                var log = new MigrationLog();
                var rewriter = new ProjectFileRewriter(projectFile, edits: context.Edits);
                var change = await rewriter.EnableImplicitUsings(FeaturesNamespace);
                if (!change.Any)
                {
                    log.Skip($"Implicit usings already enabled with {FeaturesNamespace} as a global using");
                    return log.Result;
                }

                if (change.EnabledImplicitUsings)
                    log.Ok("ImplicitUsings enabled in the project file");

                foreach (var ns in change.AddedNamespaces)
                    log.Ok($"{ns} added as a global using");

                return log.Result;
            }
        );
    }

    private Migration RemovePackage(string id, string name, string package) =>
        Migration.Define(
            id,
            name,
            $"No {package} package reference",
            async context =>
            {
                var rewriter = new ProjectFileRewriter(projectFile, edits: context.Edits);
                return await rewriter.RemovePackageReference(package)
                    ? new MigrationResult([new($"{package} package reference removed", UpgradeMessageStatus.Ok)])
                    : new MigrationResult();
            }
        );

    internal Migration ResolveDependencies() =>
        Migration.Define(
            "project.dependencies",
            "NuGet downgrades",
            "No package downgrades against the v9 dependency floors",
            async context =>
                await new NuGetDowngradeResolver().ResolveAsync(
                    options.ProjectFolder,
                    projectFile,
                    context.CancellationToken,
                    context.Edits
                ),
            UpgradeMessageStatus.Ok
        ) with
        {
            RequiresIntermediateRestore = true,
            RequiredForApplication = true,
        };

    private static string ValidateConversionRoot(string projectFolder, string? studioRoot)
    {
        if (string.IsNullOrWhiteSpace(studioRoot))
            throw new InvalidOperationException("studioRoot is required when convertPackageReferences is enabled");
        var root = Path.GetFullPath(studioRoot);
        if (!Directory.Exists(Path.Combine(root, "src", "App")))
            throw new InvalidOperationException($"studioRoot does not contain src/App: {root}");
        if (!IsSubPathOf(root, projectFolder))
            throw new InvalidOperationException(
                "convertPackageReferences is only valid for apps inside the Altinn Studio repo root"
            );
        return root;
    }

    static bool IsSubPathOf(string parentPath, string childPath)
    {
        var relative = Path.GetRelativePath(parentPath, childPath);
        return relative == "."
            || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }
}
