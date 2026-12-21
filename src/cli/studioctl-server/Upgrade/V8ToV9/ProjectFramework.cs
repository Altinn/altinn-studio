using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Moves the app project's target framework to <c>net11.0</c> and either updates its <c>Altinn.App.Api</c> and
/// <c>Altinn.App.Core</c> package references to the chosen v9 version (keeping newer versions) or replaces
/// convertible package references with project references into a local Studio checkout.
/// </summary>
internal sealed class ProjectFramework(
    StudioProjects? studioProjects = null,
    ProjectReferenceItems? parentBuildProps = null
) : IMigration
{
    /// <summary>The ID of the move to the v9 framework, which the other v9 migrations require.</summary>
    public const string MigrationId = "project.framework";

    public string Id => MigrationId;
    public string Name => "Project file";
    public string CleanMessage =>
        studioProjects is not null
            ? $"Target framework is {V9Framework.Base} and Altinn.App references use local Studio projects"
            : $"Target framework is {V9Framework.Base} and Altinn.App packages are on v{V9Packages.First.Major}";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var appBuildProps = migration.Reads(FormsAppFiles.AppBuildProps);
        var rootBuildProps = migration.Reads(FormsAppFiles.RootBuildProps);
        var appBuildTargets = migration.Reads(FormsAppFiles.AppBuildTargets);
        var rootBuildTargets = migration.Reads(FormsAppFiles.RootBuildTargets);
        var packages = studioProjects is null ? migration.Needs(V9Packages.Value) : null;
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } file)
            {
                // Without the project nothing says which version of the app library the app is on, and nothing can
                // move it. The other migrations require this one, so none of them changes the app either.
                run.Report(
                    Finding.Failed(
                        "checkout.missingProject",
                        $"The app has no project file at {AppPaths.Project}. The upgrade moves an app whose project is there."
                    )
                );
                return;
            }

            var said = ProjectFile.Read(file.Document);
            var buildProps = (run.Read(appBuildProps) ?? run.Read(rootBuildProps)) is { } props
                ? ProjectFile.Read(props.Document)
                : null;
            var buildTargets = (run.Read(appBuildTargets) ?? run.Read(rootBuildTargets)) is { } targets
                ? ProjectFile.Read(targets.Document)
                : null;

            var inheritedReferences = buildProps?.References ?? parentBuildProps;
            var appPackages = said
                .References.Packages.Where(item => FormsAppLibrary.FindName(item.Name) is not null)
                .ToList();
            var inheritedAppPackages = (inheritedReferences?.Packages ?? [])
                .Where(item => FormsAppLibrary.FindName(item.Name) is not null)
                .ToList();
            var appProjects = said
                .References.Projects.Concat(inheritedReferences?.Projects ?? [])
                .Where(IsAppLibraryProject)
                .ToList();

            var plan = packages is null ? null : run.Get(packages);
            var framework = plan is null ? V9Framework.For(said) : plan.Framework;
            if (!ValidateFramework(file.Path, said, buildProps, buildTargets, framework, run))
                return;

            if (!ValidateReferences(file.Path, appPackages, inheritedAppPackages, appProjects, run))
                return;

            var write = new ProjectFileWriter(file.Edit);
            if (studioProjects is not null)
            {
                if (!TryConvertToStudioProjects(file.Path, said, studioProjects, write, run))
                    return;
            }
            else if (appProjects.Count == 0)
            {
                if (plan?.LibraryVersion is null)
                {
                    ReportMissingTarget(file.Path, plan?.MissingLibraries ?? V9Packages.AppLibrary, run);
                    return;
                }

                plan.WriteLibrary(write);
                foreach (var move in plan.LibraryMoves)
                    run.Report(
                        Finding.Changed(
                            "project.packageFloor",
                            move.ReplacementId is { } id
                                ? $"Replaced {move.Id} {move.From} with {id} {move.To} in {file.Path}."
                                : $"Moved {move.Id} from {move.From} to {move.To} in {file.Path}.",
                            [new Evidence(file.Path, Symbol: move.Id)]
                        )
                    );
            }

            if (framework.Write(write))
                run.Report(
                    Finding.Changed(
                        "project.frameworkMoved",
                        $"Target framework moved from {framework.Current} to {framework.Target} in {file.Path}.",
                        [new Evidence(file.Path, Symbol: "TargetFramework")]
                    )
                );
        });
    }

    private static bool ValidateFramework(
        AppPath path,
        ProjectFile project,
        ProjectFile? buildProps,
        ProjectFile? buildTargets,
        [NotNullWhen(true)] V9Framework? framework,
        MigrationRun run
    )
    {
        var frameworks = project.Properties.Where(property => Is(property.Name, "TargetFramework")).ToList();
        if (
            frameworks.Count != 1
            || frameworks[0].Conditional
            || HasCustomFrameworkSetup(project)
            || HasImportedFrameworkSetup(buildProps)
            || HasImportedFrameworkSetup(buildTargets)
        )
        {
            run.Report(
                Finding.Manual(
                    "project.frameworkDeclaration",
                    $"The app's target framework is inherited, conditional, or uses a custom import. Set one explicit, unconditional TargetFramework to {V9Framework.Base} in {path} and resolve imported framework settings manually.",
                    [new Evidence(path, Symbol: "TargetFramework")]
                )
            );
            return false;
        }

        var current = frameworks[0].Value;
        if (framework is null)
        {
            run.Report(
                Finding.Manual(
                    "project.nonliteralFramework",
                    $"The app targets '{current}'. Set a single literal TargetFramework to {V9Framework.Base} manually.",
                    [new Evidence(path, Symbol: "TargetFramework")]
                )
            );
            return false;
        }

        if (framework.IsNewer)
        {
            run.Report(
                Finding.Manual(
                    "project.newerFramework",
                    $"Kept newer target framework {current}. Check its Altinn.App compatibility manually; this upgrade targets {V9Framework.Base}.",
                    [new Evidence(path, Symbol: "TargetFramework")]
                )
            );
            return false;
        }

        return true;
    }

    private bool ValidateReferences(
        AppPath path,
        List<ProjectReferenceItems.Item> appPackages,
        List<ProjectReferenceItems.Item> inheritedAppPackages,
        List<ProjectReferenceItems.Item> appProjects,
        MigrationRun run
    )
    {
        if (studioProjects is not null)
        {
            if (inheritedAppPackages.Count > 0)
            {
                run.Report(
                    Finding.Failed(
                        "project.inheritedReferences",
                        "Altinn.App package references remain in imported properties. Convert those references manually before targeting the source libraries' framework.",
                        [new Evidence(path)]
                    )
                );
                return false;
            }

            return true;
        }

        if (appProjects.Count > 0 && (appPackages.Count > 0 || inheritedAppPackages.Count > 0))
        {
            run.Report(
                Finding.Manual(
                    "project.mixedReferences",
                    "The app declares both Altinn.App package and project references. Select one dependency source and check its framework compatibility manually before updating the target framework.",
                    [new Evidence(path)]
                )
            );
            return false;
        }

        if (appProjects.Any(item => item.Conditional))
        {
            run.Report(
                Finding.Manual(
                    "project.conditionalReferences",
                    "The app selects Altinn.App source references conditionally. Check the active dependency source and its framework compatibility manually before updating the target framework.",
                    [new Evidence(path)]
                )
            );
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in appPackages)
        {
            if (
                item.Operation != ProjectReferenceItems.Operation.Include
                || item.Conditional
                || item.VersionOverride is not null
                || string.IsNullOrEmpty(item.Version)
                || !seen.Add(FormsAppLibrary.FindBaseName(item.Name) ?? item.Name)
                || (
                    !PackageVersions.TryParseExact(item.Version, out _, out _)
                    && !PackageVersions.IsRangeOrFloating(item.Version)
                )
            )
            {
                run.Report(
                    Finding.Manual(
                        "project.uneditableVersion",
                        $"Review the Altinn.App package references in {path}. Use explicit unconditional versions on the app project references or update the dependencies manually.",
                        [new Evidence(path)]
                    )
                );
                return false;
            }
        }

        if (appPackages.Any(item => PackageVersions.IsRangeOrFloating(item.Version)))
        {
            run.Report(
                Finding.Manual(
                    "project.ambiguousVersions",
                    $"The app uses floating or ranged Altinn.App versions. Select compatible exact versions at least {V9Packages.First} manually before updating its target framework.",
                    [new Evidence(path)]
                )
            );
            return false;
        }

        if (inheritedAppPackages.Any(item => !IsSupportedInheritedVersion(item)))
        {
            run.Report(
                Finding.Manual(
                    "project.inheritedVersions",
                    $"Altinn.App references in {AppPaths.BuildPropsName} have incompatible or unknown versions. Set compatible exact v{V9Packages.First.Major} versions at least {V9Packages.First} there manually before updating the app's target framework.",
                    [new Evidence(path)]
                )
            );
            return false;
        }

        return true;
    }

    private static bool TryConvertToStudioProjects(
        AppPath path,
        ProjectFile project,
        StudioProjects studioProjects,
        ProjectFileWriter write,
        MigrationRun run
    )
    {
        switch (studioProjects)
        {
            case StudioProjects.RootRequired:
                run.Report(
                    Finding.Failed(
                        "project.studioRootRequired",
                        "studioRoot is required when convertPackageReferences is enabled.",
                        [new Evidence(path)]
                    )
                );
                return false;

            case StudioProjects.MissingAppFolder { StudioRoot: var root }:
                run.Report(
                    Finding.Failed(
                        "project.studioRootMissingApp",
                        $"studioRoot does not contain src/App: {root}",
                        [new Evidence(path)]
                    )
                );
                return false;

            case StudioProjects.OutsideRoot:
                run.Report(
                    Finding.Failed(
                        "project.outsideStudioRoot",
                        "convertPackageReferences is only valid for apps inside the Altinn Studio repo root.",
                        [new Evidence(path)]
                    )
                );
                return false;

            case StudioProjects.Ready ready:
                var included = project
                    .References.Packages.Where(item => item.Operation == ProjectReferenceItems.Operation.Include)
                    .ToLookup(
                        item => FormsAppLibrary.FindBaseName(item.Name) ?? item.Name,
                        StringComparer.OrdinalIgnoreCase
                    );
                var matched = ready.Targets.Where(target => included.Contains(target.PackageId)).ToList();
                if (matched.Count == 0)
                    return true;

                var relativePaths = new List<string>(matched.Count);
                foreach (var target in matched)
                {
                    if (target.RelativePath is not { } relativePath)
                    {
                        run.Report(
                            Finding.Failed(
                                "project.sourceProjectMissing",
                                $"Project file not found: {target.ProjectPath}. Cannot convert {target.PackageId} safely.",
                                [new Evidence(path, Symbol: target.PackageId)]
                            )
                        );
                        return false;
                    }

                    relativePaths.Add(relativePath);
                }

                foreach (var item in matched.SelectMany(target => included[target.PackageId]))
                    write.RemovePackageReference(item.Name);
                write.AddProjectReferences([.. relativePaths]);
                run.Report(
                    Finding.Changed(
                        "project.sourceReferences",
                        $"Altinn.App package references replaced with project references into {ready.StudioRoot}.",
                        [new Evidence(path)]
                    )
                );
                return true;

            default:
                throw new InvalidOperationException($"Unexpected Studio projects state: {studioProjects}");
        }
    }

    private static void ReportMissingTarget(AppPath path, IReadOnlyList<string> missing, MigrationRun run)
    {
        run.Report(
            missing.Count > 0
                ? Finding.Failed(
                    "project.packageSearchFailed",
                    $"Could not read {string.Join(", ", missing)} from the app's package sources. Check the NuGet configuration and network access.",
                    [new Evidence(path)]
                )
                : Finding.Failed(
                    "project.noCompatibleTarget",
                    $"Could not find a common Altinn.App.Api/Altinn.App.Core version with major version {V9Packages.First.Major} at least {V9Packages.First} in the configured package sources.",
                    [new Evidence(path)]
                )
        );
    }

    private static bool IsSupportedInheritedVersion(ProjectReferenceItems.Item item) =>
        PackageVersions.TryReadEditable(item, out var version, out _)
        && version.Major == V9Packages.First.Major
        && version >= V9Packages.First;

    private static bool HasImportedFrameworkSetup(ProjectFile? file) =>
        file is not null
        && (file.Properties.Any(property => Is(property.Name, "TargetFramework")) || HasCustomFrameworkSetup(file));

    private static bool HasCustomFrameworkSetup(ProjectFile file) =>
        file.ImportsFiles || file.Properties.Any(property => IsCustomFrameworkProperty(property.Name));

    private static bool IsCustomFrameworkProperty(string name) =>
        Is(name, "TargetFrameworks")
        || Is(name, "DirectoryBuildPropsPath")
        || Is(name, "DirectoryBuildTargetsPath")
        || Is(name, "ImportDirectoryBuildProps")
        || Is(name, "ImportDirectoryBuildTargets");

    internal static bool IsAppLibraryProject(ProjectReferenceItems.Item item) =>
        item.Operation == ProjectReferenceItems.Operation.Include
        && (
            item.Name.Contains(FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase)
            || item.Name.Contains(FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase)
        );

    private static bool Is(string name, string expected) =>
        string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
}
