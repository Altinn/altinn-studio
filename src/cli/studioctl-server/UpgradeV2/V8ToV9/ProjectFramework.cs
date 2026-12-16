using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves the app project's target framework to <c>net11.0</c> and either updates its <c>Altinn.App.Api</c> and
/// <c>Altinn.App.Core</c> package references to the chosen v9 version (keeping newer versions) or replaces
/// convertible package references with project references into a local Studio checkout.
/// </summary>
internal sealed partial class ProjectFramework(
    StudioProjects? studioProjects = null,
    ProjectReferenceItems? parentBuildProps = null
) : IMigration
{
    /// <summary>The base framework v9 of the app library runs on.</summary>
    public const string TargetFramework = "net11.0";

    private const int SourceMajorVersion = 8;

    private static readonly Version _targetFrameworkVersion = new(11, 0);

    public string Id => "project.framework";
    public string Name => "Project file";
    public string CleanMessage =>
        studioProjects is not null
            ? $"Target framework is {TargetFramework} and Altinn.App references use local Studio projects"
            : $"Target framework is {TargetFramework} and Altinn.App packages are on v{V9Packages.First.Major}";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var appBuildProps = migration.Reads(FormsAppFiles.AppBuildProps);
        var rootBuildProps = migration.Reads(FormsAppFiles.RootBuildProps);
        var appBuildTargets = migration.Reads(FormsAppFiles.AppBuildTargets);
        var rootBuildTargets = migration.Reads(FormsAppFiles.RootBuildTargets);
        var appPackagesProps = migration.Reads(FormsAppFiles.AppPackagesProps);
        var rootPackagesProps = migration.Reads(FormsAppFiles.RootPackagesProps);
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
            var buildPropsFile = run.Read(appBuildProps) ?? run.Read(rootBuildProps);
            var buildProps = buildPropsFile is not null ? ProjectFile.Read(buildPropsFile.Document) : null;
            var buildTargets = (run.Read(appBuildTargets) ?? run.Read(rootBuildTargets)) is { } targets
                ? ProjectFile.Read(targets.Document)
                : null;
            var packagesPropsFile = run.Read(appPackagesProps) ?? run.Read(rootPackagesProps);

            var inheritedReferences = buildProps?.References ?? parentBuildProps;
            var appPackages = said.References.Packages.Where(item => V9Packages.IsAppLibrary(item.Name)).ToList();
            var inheritedAppPackages = (inheritedReferences?.Packages ?? [])
                .Where(item => V9Packages.IsAppLibrary(item.Name))
                .ToList();
            var appProjects = said
                .References.Projects.Concat(inheritedReferences?.Projects ?? [])
                .Where(IsAppLibraryProject)
                .ToList();

            if (!CheckSupportedSource(file, buildPropsFile, packagesPropsFile, appPackages, appProjects, run))
                return;

            if (
                !TryPlanFramework(
                    file.Path,
                    said,
                    buildProps,
                    buildTargets,
                    run,
                    out var currentFramework,
                    out var desiredFramework
                )
            )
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
                var published = packages is not null ? run.Get(packages) : null;
                if (!TryResolveTarget(file.Path, published, run, out var target))
                    return;

                foreach (var item in appPackages)
                {
                    if (!PackageVersions.TryParseExact(item.Version, out var current, out _) || current >= target)
                        continue;

                    write.SetPackageReferenceVersion(item.Name, target.ToString());
                    run.Report(
                        Finding.Changed(
                            "project.packageFloor",
                            $"Moved {item.Name} from {item.Version} to {target} in {file.Path}.",
                            [new Evidence(file.Path, Symbol: item.Name)]
                        )
                    );
                }

                // Upgraded async methods may have nothing to await (CS1998), and templates suppress XML doc warnings (CS1591).
                write.IgnoreWarnings("1591", "1998");
            }

            if (!string.Equals(currentFramework, desiredFramework, StringComparison.OrdinalIgnoreCase))
            {
                write.SetProperty("TargetFramework", desiredFramework);
                run.Report(
                    Finding.Changed(
                        "project.frameworkMoved",
                        $"Target framework moved from {currentFramework} to {desiredFramework} in {file.Path}.",
                        [new Evidence(file.Path, Symbol: "TargetFramework")]
                    )
                );
            }
        });
    }

    private static bool CheckSupportedSource(
        OpenFile<ProjectFileDocument> file,
        ReadFile<ProjectFileDocument>? buildPropsFile,
        ReadFile<ProjectFileDocument>? packagesPropsFile,
        List<ProjectReferenceItems.Item> appPackages,
        List<ProjectReferenceItems.Item> appProjects,
        MigrationRun run
    )
    {
        if (appProjects.Count > 0)
            return true;

        var editable = appPackages.Select(EditableAppPackage).OfType<FormsAppLibrary>().ToList();
        if (
            editable.Count == appPackages.Count
            && editable.Any(package => package.Name == FormsAppLibrary.ApiPackageName)
            && (
                editable.All(package => package.TargetsMajor(SourceMajorVersion))
                || editable.All(package => package.TargetsMajor(V9Packages.First.Major))
            )
        )
            return true;

        // An exact v8 version resolved from a property or central package management still permits read-only checks.
        if (IsUneditableV8Source(file, buildPropsFile, packagesPropsFile, appPackages))
        {
            ReportUneditableVersion(file.Path, run);
            return false;
        }

        ReportUnsupportedSource(file.Path, run);
        return false;
    }

    private static FormsAppLibrary? EditableAppPackage(ProjectReferenceItems.Item item) =>
        item is { Operation: ProjectReferenceItems.Operation.Include, Conditional: false, VersionOverride: null }
        && FormsAppLibrary.TryParse(new PackageReference(item.Name, item.Version), out var library)
            ? library
            : null;

    private static bool IsUneditableV8Source(
        OpenFile<ProjectFileDocument> file,
        ReadFile<ProjectFileDocument>? buildPropsFile,
        ReadFile<ProjectFileDocument>? packagesPropsFile,
        List<ProjectReferenceItems.Item> appPackages
    )
    {
        if (!appPackages.Any(item => FormsAppLibrary.FindName(item.Name) == FormsAppLibrary.ApiPackageName))
            return false;

        var reader = new AppDescriptionReader();
        reader.Read(file.Path, file.Document.Content.Value);
        if (buildPropsFile is not null)
            reader.Read(buildPropsFile.Path, buildPropsFile.Document.Content.Value);
        if (packagesPropsFile is not null)
            reader.Read(packagesPropsFile.Path, packagesPropsFile.Document.Content.Value);

        if (
            reader.Build()
            is not AppDescription.FormsApp.LibraryV8OrEarlier
            {
                Library: { Name: FormsAppLibrary.ApiPackageName, Major: SourceMajorVersion, SemanticVersion: not null },
                AppProject: ProjectDescription.WellFormed project,
            }
        )
            return false;

        foreach (var reference in project.PackageReferences)
        {
            if (FormsAppLibrary.FindName(reference.Name) is null)
                continue;
            if (!FormsAppLibrary.TryParse(reference, out var library) || !library.TargetsMajor(SourceMajorVersion))
                return false;
        }

        return true;
    }

    private static void ReportUneditableVersion(AppPath path, MigrationRun run) =>
        run.Report(
            Finding.Manual(
                "project.uneditableVersion",
                $"Review the Altinn.App package references in {path}. Use explicit unconditional versions on the app project references or update the dependencies manually.",
                [new Evidence(path)]
            )
        );

    private static void ReportUnsupportedSource(AppPath path, MigrationRun run) =>
        run.Report(
            Finding.Failed(
                "project.unsupportedSource",
                $"Version(s) in {path} are not supported for the v{SourceMajorVersion} to v{V9Packages.First.Major} upgrade. "
                    + $"This upgrade starts with apps on version {SourceMajorVersion}.x and can resume apps already moved to {V9Packages.First.Major}.x. "
                    + "Ensure Altinn.App.Api and any explicit Altinn.App.Core reference use the same supported major version.",
                [new Evidence(path)]
            )
        );

    private static bool TryPlanFramework(
        AppPath path,
        ProjectFile project,
        ProjectFile? buildProps,
        ProjectFile? buildTargets,
        MigrationRun run,
        out string current,
        out string desired
    )
    {
        current = "";
        desired = "";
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
                    $"The app's target framework is inherited, conditional, or uses a custom import. Set one explicit, unconditional TargetFramework to {TargetFramework} in {path} and resolve imported framework settings manually.",
                    [new Evidence(path, Symbol: "TargetFramework")]
                )
            );
            return false;
        }

        current = frameworks[0].Value;
        var match = FrameworkPattern().Match(current);
        if (!match.Success)
        {
            run.Report(
                Finding.Manual(
                    "project.nonliteralFramework",
                    $"The app targets '{current}'. Set a single literal TargetFramework to {TargetFramework} manually.",
                    [new Evidence(path, Symbol: "TargetFramework")]
                )
            );
            return false;
        }

        if (Version.Parse(match.Groups["version"].Value) > _targetFrameworkVersion)
        {
            run.Report(
                Finding.Manual(
                    "project.newerFramework",
                    $"Kept newer target framework {current}. Check its Altinn.App compatibility manually; this upgrade targets {TargetFramework}.",
                    [new Evidence(path, Symbol: "TargetFramework")]
                )
            );
            return false;
        }

        desired = TargetFramework + match.Groups["platform"].Value;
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
                || !seen.Add(item.Name)
                || (
                    !PackageVersions.TryParseExact(item.Version, out _, out _)
                    && !PackageVersions.IsRangeOrFloating(item.Version)
                )
            )
            {
                ReportUneditableVersion(path, run);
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
                var included = new HashSet<string>(
                    project
                        .References.Packages.Where(item => item.Operation == ProjectReferenceItems.Operation.Include)
                        .Select(item => item.Name),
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

                foreach (var target in matched)
                    write.RemovePackageReference(target.PackageId);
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

    private static bool TryResolveTarget(
        AppPath path,
        PublishedPackages? published,
        MigrationRun run,
        out NuGetVersion target
    )
    {
        target = V9Packages.First;
        if (published is null || V9Packages.AppLibrary.Any(id => published.Find(id) is null))
        {
            var missing = published is null
                ? string.Join(", ", V9Packages.AppLibrary)
                : string.Join(", ", V9Packages.AppLibrary.Where(id => published.Find(id) is null));
            run.Report(
                Finding.Failed(
                    "project.packageSearchFailed",
                    $"Could not read {missing} from the app's package sources. Check the NuGet configuration and network access.",
                    [new Evidence(path)]
                )
            );
            return false;
        }

        if (V9Packages.Target(published) is not { } resolved)
        {
            run.Report(
                Finding.Failed(
                    "project.noCompatibleTarget",
                    $"Could not find a common Altinn.App.Api/Altinn.App.Core version with major version {V9Packages.First.Major} at least {V9Packages.First} in the configured package sources.",
                    [new Evidence(path)]
                )
            );
            return false;
        }

        target = resolved;
        return true;
    }

    private static bool IsSupportedInheritedVersion(ProjectReferenceItems.Item item) =>
        item.Operation == ProjectReferenceItems.Operation.Include
        && !item.Conditional
        && item.VersionOverride is null
        && PackageVersions.TryParseExact(item.Version, out var version, out _)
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

    private static bool IsAppLibraryProject(ProjectReferenceItems.Item item) =>
        item.Operation == ProjectReferenceItems.Operation.Include
        && (
            item.Name.Contains(FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase)
            || item.Name.Contains(FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase)
        );

    private static bool Is(string name, string expected) =>
        string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(
        @"^net(?<version>\d+\.\d+)(?<platform>-[a-z][a-z0-9.]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex FrameworkPattern();
}
