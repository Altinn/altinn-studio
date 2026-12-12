using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProjectChecks;

/// <summary>
/// Checks the project file for unsupported versions for the 'v8Tov9' upgrade
/// </summary>
internal sealed class ProjectChecks
{
    private readonly XDocument _doc;
    private readonly XDocument? _directoryBuildProps;
    private readonly PackageReference[] _packages;

    public ProjectChecks(string projectFilePath)
    {
        _doc = XDocument.Parse(File.ReadAllText(projectFilePath));
        _directoryBuildProps = LoadDirectoryBuildProps(projectFilePath);
        // Only direct declarations with the spelling the project editor can rewrite count here.
        // Common also describes references from properties, imports and other projects.
        _packages =
        [
            .. AltinnPackageReferences(_doc)
                .Where(package => package.Name is FormsAppLibrary.ApiPackageName or FormsAppLibrary.CorePackageName),
        ];
    }

    /// <summary>Local source checkouts use project references instead of versioned packages.</summary>
    public bool SupportedSourceVersion() => HasAltinnProjectReferences() || TargetsMajor(8);

    // Knowing a central package version does not grant the project editor a safe place to change it.
    public string? UneditableSourceVersion(AppDescription? source) =>
        ApiReferences().ToArray() is [{ Version: null }]
        && source
            is AppDescription.FormsApp.V8
            {
                Library: { Name: FormsAppLibrary.ApiPackageName, SemanticVersion: not null } library
            }
            ? library.Version
            : null;

    /// <summary>Allow resuming after the project moved to v9, even if the app still has a legacy frontend.</summary>
    public bool IsTargetVersion() => TargetsMajor(9);

    // The API brings Core transitively. If Core is also declared, all declarations must agree. The command
    // accepts conventional ranges like [8,9) without drawing conclusions about the exact restored version.
    private bool TargetsMajor(int major) =>
        _packages.Any(package => package.Name == FormsAppLibrary.ApiPackageName)
        && _packages.All(package => FormsAppLibrary.TryParse(package, out var library) && library.TargetMajor == major);

    private IEnumerable<PackageReference> ApiReferences() =>
        _packages.Where(package => package.Name == FormsAppLibrary.ApiPackageName);

    public bool HasAmbiguousPackageVersions() => _packages.Any(package => IsAmbiguousVersion(package.Version));

    public bool HasUnsupportedInheritedPackageVersions(string minimumVersion)
    {
        var minimum = NuGetVersion.Parse(minimumVersion);
        return AltinnPackageReferences(_directoryBuildProps)
            .Any(package =>
                PinnedPackageVersion.Parse(package.Version) is not { } version
                || version.Major != minimum.Major
                || version < minimum
            );
    }

    private static bool IsAmbiguousVersion(string? value)
    {
        return value is not null && VersionRange.TryParse(value, out _) && PinnedPackageVersion.Parse(value) is null;
    }

    /// <summary>A retained range or differing conditional pins cannot select one app-dist schema version.</summary>
    public string? AppPackageVersion()
    {
        var versions = ApiReferences()
            .Select(package => package.Version)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return versions.Count == 1 ? PinnedPackageVersion.Parse(versions[0])?.ToNormalizedString() : null;
    }

    /// <summary>
    /// Checks if the project uses ProjectReference for Altinn.App.Core or Altinn.App.Api
    /// instead of PackageReference (typical for local development setups).
    /// </summary>
    public bool HasAltinnProjectReferences() => AltinnProjectReferences().Any();

    public bool HasConditionalAltinnProjectReferences() =>
        AltinnProjectReferences()
            .Any(reference => reference.AncestorsAndSelf().Any(element => element.Attribute("Condition") is not null));

    private IEnumerable<XElement> AltinnProjectReferences() =>
        new[] { _doc, _directoryBuildProps }
            .SelectMany(doc => doc?.Root?.Elements("ItemGroup").Elements("ProjectReference") ?? [])
            .Where(reference =>
                reference.Attribute("Include")?.Value is { } path
                && (
                    path.Contains(FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase)
                    || path.Contains(FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase)
                )
            );

    /// <summary>Mixed declarations may select packages or source conditionally; do not assume source compatibility.</summary>
    public bool HasMixedAltinnReferences() => HasAltinnProjectReferences() && HasAltinnPackageReferences();

    public bool HasInheritedAltinnPackageReferences() => AltinnPackageReferences(_directoryBuildProps).Any();

    private bool HasAltinnPackageReferences() =>
        AltinnPackageReferences(_doc).Any() || HasInheritedAltinnPackageReferences();

    private static IEnumerable<PackageReference> AltinnPackageReferences(XDocument? document)
    {
        foreach (var element in document?.Root?.Elements("ItemGroup").Elements("PackageReference") ?? [])
        {
            if (
                element.Attribute("Include")?.Value is { } name
                && (
                    name.Equals(FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase)
                )
            )
                yield return new PackageReference(name, element.Attribute("Version")?.Value);
        }
    }

    private static XDocument? LoadDirectoryBuildProps(string projectFilePath)
    {
        for (
            var directory = Path.GetDirectoryName(Path.GetFullPath(projectFilePath));
            directory is not null;
            directory = Path.GetDirectoryName(directory)
        )
        {
            var path = Path.Combine(directory, "Directory.Build.props");
            if (File.Exists(path))
                return XDocument.Load(path);
        }

        return null;
    }
}
