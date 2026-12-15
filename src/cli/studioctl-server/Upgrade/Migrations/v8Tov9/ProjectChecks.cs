using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Common describes the source, including versions obtained from properties and central management.
/// This editor can replace only direct, unconditional Version attributes in the app project.
/// </summary>
internal sealed class ProjectChecks
{
    private readonly ProjectReferenceItems.Item[] _projects;
    private readonly ProjectReferenceItems.Item[] _packages;
    private readonly ProjectReferenceItems.Item[] _inheritedPackages;
    private readonly FormsAppLibrary[] _editable;

    public ProjectChecks(AppDescription source, ProjectReferenceItems? inheritedBuildProps = null)
    {
        if (source.AppProject is not ProjectDescription.WellFormed project)
            throw new InvalidDataException("Cannot read the app project.");

        var buildProps = project.BuildPropsReferences ?? inheritedBuildProps;
        DeclaredLibrary = source switch
        {
            AppDescription.FormsApp.LibraryV8OrEarlier v8 => v8.Library,
            AppDescription.FormsApp.LibraryV9OrLater v9 => v9.Library,
            AppDescription.FormsApp.Inconsistent inconsistent => inconsistent.Library,
            _ => null,
        };
        _packages = [.. project.Declarations.Packages.Where(IsAppPackage)];
        _inheritedPackages = [.. (buildProps?.Packages ?? []).Where(IsAppPackage)];
        _projects = [.. project.Declarations.Projects.Concat(buildProps?.Projects ?? []).Where(IsAppProject)];
        _editable = [.. _packages.Select(EditableVersion).OfType<FormsAppLibrary>()];
        if (
            DeclaredLibrary is { Name: FormsAppLibrary.ApiPackageName, Major: 8, SemanticVersion: not null }
            && HasConsistentMajor(project, 8)
            && _packages.Any(item => FormsAppLibrary.FindName(item.Name) == FormsAppLibrary.ApiPackageName)
            && _editable.Length != _packages.Length
        )
            UneditableSourceVersion = DeclaredLibrary.Version;
    }

    private static bool HasConsistentMajor(ProjectDescription.WellFormed project, int major)
    {
        foreach (var reference in project.PackageReferences)
        {
            if (FormsAppLibrary.FindName(reference.Name) is null)
                continue;
            if (!FormsAppLibrary.TryParse(reference, out var library) || !library.TargetsMajor(major))
                return false;
        }
        return true;
    }

    /// <summary>What the source files establish before restoring anything.</summary>
    public FormsAppLibrary? DeclaredLibrary { get; }

    /// <summary>Local source checkouts use project references instead of versioned packages.</summary>
    public bool SupportedSourceVersion() => HasAltinnProjectReferences() || TargetsMajor(8);

    // An exact shared v8 version still permits read-only checks against the original documents.
    public string? UneditableSourceVersion { get; }

    /// <summary>Allow resuming a v9 project even when it still has a legacy frontend.</summary>
    public bool IsTargetVersion() => TargetsMajor(9);

    // An explicit Core reference must agree with the API. Conventional [8,9) is accepted for
    // upgrading, even though the range is insufficient to prove which package NuGet will use.
    private bool TargetsMajor(int major) =>
        _editable.Length == _packages.Length
        && _editable.Any(package => package.Name == FormsAppLibrary.ApiPackageName)
        && _editable.All(package => package.TargetsMajor(major));

    /// <summary>
    /// Recheck the actual candidate declarations after all project edits and restore repairs.
    /// A successful restore alone can still leave the API on v8 and Core on v9.
    /// </summary>
    internal bool PreservesPackageTarget(AppDescription candidate, SemanticVersion selected)
    {
        if (candidate.AppProject is not ProjectDescription.WellFormed)
            return false;

        var after = new ProjectChecks(candidate);
        if (
            !after.TargetsMajor(selected.Major)
            || after.HasAltinnProjectReferences()
            || _editable.Length != _packages.Length
            || _editable.Length != after._editable.Length
        )
            return false;

        // Keep each explicit reference, including a higher pin on a resumed upgrade.
        // Comparing by package and version allows unrelated project edits to reorder items.
        return Packages(this)
            .Zip(Packages(after))
            .All(pair =>
                pair.First.Name == pair.Second.Name
                && pair.Second.SemanticVersion is { } version
                && version >= selected
                && (pair.First.SemanticVersion is not { } previous || version >= previous)
            );

        static IEnumerable<FormsAppLibrary> Packages(ProjectChecks checks) =>
            checks._editable.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.SemanticVersion);
    }

    public bool HasAmbiguousPackageVersions() => _editable.Any(package => package.SemanticVersion is null);

    public bool HasUnsupportedInheritedPackageVersions(string minimumVersion)
    {
        var minimum = SemanticVersion.Parse(minimumVersion);
        return _inheritedPackages.Any(item =>
            !FormsAppLibrary.TryParse(new PackageReference(item.Name, item.Version), out var library)
            || library.SemanticVersion is not { } version
            || version.Major != minimum.Major
            || version < minimum
        );
    }

    public bool HasAltinnProjectReferences() => _projects.Length > 0;

    public bool HasConditionalAltinnProjectReferences() => _projects.Any(item => item.Conditional);

    public bool HasMixedAltinnReferences() =>
        HasAltinnProjectReferences() && (_packages.Length > 0 || HasInheritedAltinnPackageReferences());

    public bool HasInheritedAltinnPackageReferences() => _inheritedPackages.Length > 0;

    private static bool IsAppPackage(ProjectReferenceItems.Item item) =>
        AltinnPackageReferences.PackageName(item.Name) is not null;

    private static FormsAppLibrary? EditableVersion(ProjectReferenceItems.Item item) =>
        item
            is {
                Operation: ProjectReferenceItems.Operation.Include,
                Conditional: false,
                VersionAttribute: true,
                VersionOverride: null
            }
        && FormsAppLibrary.TryParse(new PackageReference(item.Name, item.Version), out var package)
            ? package
            : null;

    /// <summary>
    /// Creates checks for an upgrade workspace, also reading a parent <c>Directory.Build.props</c>
    /// within the enclosing repository or Studio root when the app folder itself has none (such as
    /// in-repo Studio test apps under <c>src/test/apps/</c>).
    /// </summary>
    internal static ProjectChecks ForApp(UpgradeApp app, string? studioRoot = null)
    {
        var inherited =
            app.Description.AppProject is ProjectDescription.WellFormed { BuildPropsReferences: null }
            && !HasLocalBuildProps(app.Paths.Source)
                ? ReadParentBuildProps(app.Paths.Source, studioRoot)
                : null;
        return new ProjectChecks(app.Description, inherited);
    }

    private static bool HasLocalBuildProps(string sourceRoot) =>
        File.Exists(Path.Combine(sourceRoot, AppPaths.App, AppPaths.BuildPropsName))
        || File.Exists(Path.Combine(sourceRoot, AppPaths.BuildPropsName));

    private static ProjectReferenceItems? ReadParentBuildProps(string sourceRoot, string? studioRoot)
    {
        var normalizedSource = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot));
        var stopAt = ResolveParentBoundary(normalizedSource, studioRoot);
        if (stopAt is null)
            return null;

        for (
            var dir = Path.GetDirectoryName(normalizedSource);
            dir is not null && IsWithinBoundary(dir, stopAt);
            dir = Path.GetDirectoryName(dir)
        )
        {
            var candidate = Path.Combine(dir, AppPaths.BuildPropsName);
            if (File.Exists(candidate))
                return TryParseBuildProps(candidate);
            if (string.Equals(Path.TrimEndingDirectorySeparator(dir), stopAt, StringComparison.Ordinal))
                break;
        }
        return null;
    }

    private static string? ResolveParentBoundary(string normalizedSource, string? studioRoot)
    {
        if (!string.IsNullOrWhiteSpace(studioRoot))
        {
            var normalizedStudio = Path.TrimEndingDirectorySeparator(Path.GetFullPath(studioRoot));
            if (IsWithinBoundary(normalizedSource, normalizedStudio))
                return normalizedStudio;
        }

        for (var dir = Path.GetDirectoryName(normalizedSource); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var gitPath = Path.Combine(dir, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath))
                return Path.TrimEndingDirectorySeparator(dir);
        }
        return null;
    }

    private static bool IsWithinBoundary(string directory, string boundary)
    {
        var normalized = Path.TrimEndingDirectorySeparator(directory);
        return string.Equals(normalized, boundary, StringComparison.Ordinal)
            || normalized.StartsWith(boundary + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static ProjectReferenceItems? TryParseBuildProps(string path)
    {
        try
        {
            var document = XDocument.Load(path);
            var packages = new List<ProjectReferenceItems.Item>();
            var projects = new List<ProjectReferenceItems.Item>();
            foreach (var element in document.Descendants())
            {
                var local = element.Name.LocalName;
                if (local is not ("PackageReference" or "ProjectReference"))
                    continue;
                var conditional = element.AncestorsAndSelf().Any(node => node.Attribute("Condition") is not null);
                ProjectReferenceItems.Operation operation;
                string? rawName;
                if (element.Attribute("Include") is { } include)
                {
                    operation = ProjectReferenceItems.Operation.Include;
                    rawName = include.Value;
                }
                else if (element.Attribute("Update") is { } update)
                {
                    operation = ProjectReferenceItems.Operation.Update;
                    rawName = update.Value;
                }
                else if (element.Attribute("Remove") is { } remove)
                {
                    operation = ProjectReferenceItems.Operation.Remove;
                    rawName = remove.Value;
                }
                else
                {
                    continue;
                }

                var versionAttr = AltinnPackageReferences.VersionAttribute(element);
                var versionElem = element
                    .Elements()
                    .FirstOrDefault(e => e.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase));
                var version = versionAttr?.Value ?? versionElem?.Value;
                var versionOverride =
                    element.Attribute("VersionOverride")?.Value
                    ?? element
                        .Elements()
                        .FirstOrDefault(e =>
                            e.Name.LocalName.Equals("VersionOverride", StringComparison.OrdinalIgnoreCase)
                        )
                        ?.Value;

                foreach (
                    var name in rawName.Split(
                        ';',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                    )
                )
                {
                    var item = new ProjectReferenceItems.Item(
                        operation,
                        name,
                        version,
                        versionOverride,
                        conditional,
                        versionAttr is not null
                    );
                    if (local == "PackageReference")
                        packages.Add(item);
                    else
                        projects.Add(item);
                }
            }
            return new ProjectReferenceItems([.. packages], [.. projects]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    private static bool IsAppProject(ProjectReferenceItems.Item item) =>
        item.Operation == ProjectReferenceItems.Operation.Include
        && (
            item.Name.Contains(FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase)
            || item.Name.Contains(FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase)
        );
}
