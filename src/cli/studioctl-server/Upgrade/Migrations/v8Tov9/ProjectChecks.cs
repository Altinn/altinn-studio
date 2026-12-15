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
    private readonly bool _referencesFiksClient;

    private const string FiksClientPackageName = "Altinn.App.Clients.Fiks";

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
        _inheritedPackages = [.. (buildProps?.Packages ?? []).Where(item => IsAppPackage(item) || IsFiksClient(item))];
        _projects = [.. project.Declarations.Projects.Concat(buildProps?.Projects ?? []).Where(IsAppProject)];
        _editable = [.. _packages.Select(EditableVersion).OfType<FormsAppLibrary>()];
        _referencesFiksClient = project.Declarations.Packages.Concat(buildProps?.Packages ?? []).Any(IsFiksClient);
        if (
            DeclaredLibrary is { Major: 8, SemanticVersion: not null } declared
            && AltinnPackageReferences.ReleasedName(declared.Name) == FormsAppLibrary.ApiPackageName
            && HasConsistentMajor(project, 8)
            && _packages.Any(item => AltinnPackageReferences.ReleasedName(item.Name) == FormsAppLibrary.ApiPackageName)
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
        && _editable.Any(package => ReleasedName(package) == FormsAppLibrary.ApiPackageName)
        && _editable.All(package => package.TargetsMajor(major));

    /// <summary>Whether the project references Altinn.App.Clients.Fiks, which is released with Altinn.App.Api.</summary>
    public bool ReferencesFiksClient() => _referencesFiksClient;

    private static string? ReleasedName(FormsAppLibrary package) => AltinnPackageReferences.ReleasedName(package.Name);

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
            || after._editable.Any(static package => package.IsExperimental)
        )
            return false;

        // Keep each explicit reference, including a higher pin on a resumed upgrade. A pull request build moves to its
        // released package, and joins a released reference to it under the same conditions.
        var before = Packages(this);
        var planned = Packages(after);
        return before.Keys.Order(StringComparer.Ordinal).SequenceEqual(planned.Keys.Order(StringComparer.Ordinal))
            && planned.All(pair =>
                pair.Value.All(version => version is { } v && v >= selected)
                && before[pair.Key].All(previous => previous is not { } p || pair.Value.All(version => version >= p))
            );

        static Dictionary<string, List<SemanticVersion?>> Packages(ProjectChecks checks) =>
            checks
                ._editable.GroupBy(p => ReleasedName(p) ?? p.Name, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Where(p => !p.IsExperimental).Select(p => p.SemanticVersion).ToList(),
                    StringComparer.Ordinal
                );
    }

    public bool HasAmbiguousPackageVersions() => _editable.Any(package => package.SemanticVersion is null);

    public bool HasUnsupportedInheritedPackageVersions(string minimumVersion)
    {
        var minimum = SemanticVersion.Parse(minimumVersion);
        return _inheritedPackages.Any(item =>
            // The project file upgrade moves a pull request build to the released package only in the app's project.
            item.Name.Trim().EndsWith(FormsAppLibrary.ExperimentalSuffix, StringComparison.OrdinalIgnoreCase)
            || !FormsAppLibrary.TryParse(
                new PackageReference(FormsAppLibrary.ApiPackageName, item.Version),
                out var library
            )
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

    private static bool IsFiksClient(ProjectReferenceItems.Item item) =>
        ProjectFileRewriter.AppPackageName(item.Name.Trim()) == FiksClientPackageName;

    private static bool IsAppPackage(ProjectReferenceItems.Item item) =>
        AltinnPackageReferences.ReleasedName(item.Name) is not null;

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
            return ProjectReferenceItems.TryParse(File.ReadAllBytes(path), out var items) ? items : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
