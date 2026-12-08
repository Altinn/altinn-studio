using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProjectChecks;

/// <summary>
/// Checks the project file for unsupported versions for the 'v8Tov9' upgrade
/// </summary>
internal sealed class ProjectChecks
{
    private static readonly NuGetVersion _nineZero = new(9, 0, 0);

    private readonly XDocument _doc;
    private readonly XDocument? _directoryBuildProps;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProjectChecks"/> class.
    /// </summary>
    /// <param name="projectFilePath">Path to the project file to check</param>
    public ProjectChecks(string projectFilePath)
    {
        var xmlString = File.ReadAllText(projectFilePath);
        _doc = XDocument.Parse(xmlString);
        _directoryBuildProps = LoadDirectoryBuildProps(projectFilePath);
    }

    /// <summary>
    /// Verifies that the project is using a supported version of Altinn.App.Api (and, if explicitly
    /// declared, Altinn.App.Core) for the 'v8Tov9' upgrade. Accepts versions &gt;= 8.0.0 and &lt; 9.0.0,
    /// including NuGet range/bracket syntax (e.g. "[8.11.3]", "[8.0,9.0)", "8.*").
    /// Also allows projects using ProjectReference instead of PackageReference (e.g., local development).
    /// </summary>
    /// <returns>True if Altinn.App.Api is present and in the supported version range (and Altinn.App.Core,
    /// if present, is too), or if using project references</returns>
    public bool SupportedSourceVersion()
    {
        // Check if using project references instead of package references
        if (HasAltinnProjectReferences())
        {
            return true;
        }

        // Altinn.App.Api is required; it pulls in a compatible Altinn.App.Core transitively.
        var altinnAppApiElements = GetAltinnAppApiElement();
        if (altinnAppApiElements.Count == 0)
        {
            return false;
        }

        // Check all Altinn.App.Api versions
        if (
            altinnAppApiElements
                .Select(ProjectFileRewriter.VersionOf)
                .Any(altinnAppApiVersion => !SupportedSourceVersion(altinnAppApiVersion))
        )
        {
            return false;
        }

        // Altinn.App.Core is only validated if explicitly declared; otherwise it's obtained
        // transitively via Altinn.App.Api and there's nothing explicit to check.
        var altinnAppCoreElements = GetAltinnAppCoreElement();
        if (altinnAppCoreElements.Count == 0)
        {
            return true;
        }

        return altinnAppCoreElements
            .Select(ProjectFileRewriter.VersionOf)
            .All(altinnAppCoreVersion => SupportedSourceVersion(altinnAppCoreVersion));
    }

    /// <summary>
    /// Returns whether all declared Altinn.App package versions already target v9. This lets an
    /// interrupted or completed upgrade resume without treating its own project-file change as an
    /// unsupported source version.
    /// </summary>
    public bool IsTargetVersion()
    {
        var apiElements = GetAltinnAppApiElement();
        if (apiElements.Count == 0)
            return false;

        var packageElements = apiElements.Concat(GetAltinnAppCoreElement()).ToList();
        return packageElements.Select(ProjectFileRewriter.VersionOf).All(version => HasMajorVersion(version, 9));
    }

    /// <summary>Whether the project references Altinn.App.Clients.Fiks, which is released with Altinn.App.Api.</summary>
    public bool ReferencesFiksClient() =>
        PackageReferences(_doc, "Altinn.App.Clients.Fiks")
            .Concat(PackageReferences(_directoryBuildProps, "Altinn.App.Clients.Fiks"))
            .Any();

    public bool HasAmbiguousPackageVersions() =>
        GetAltinnAppApiElement()
            .Concat(GetAltinnAppCoreElement())
            .Any(package => IsAmbiguousVersion(ProjectFileRewriter.VersionOf(package)));

    public bool HasUnsupportedInheritedPackageVersions(string minimumVersion)
    {
        var minimum = NuGetVersion.Parse(minimumVersion);
        return AltinnPackageReferences(_directoryBuildProps)
            .Any(package =>
                // The project file upgrade moves a pull request build to the released package only in the app's project.
                !string.Equals(
                    package.Attribute("Include")?.Value,
                    ProjectFileRewriter.AppPackageName(package.Attribute("Include")?.Value),
                    StringComparison.OrdinalIgnoreCase
                )
                || PinnedPackageVersion.Parse(ProjectFileRewriter.VersionOf(package)) is not { } version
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
        var versions = GetAltinnAppApiElement()
            .Select(ProjectFileRewriter.VersionOf)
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
                    path.Contains("Altinn.App.Core", StringComparison.OrdinalIgnoreCase)
                    || path.Contains("Altinn.App.Api", StringComparison.OrdinalIgnoreCase)
                )
            );

    /// <summary>Mixed declarations may select packages or source conditionally; do not assume source compatibility.</summary>
    public bool HasMixedAltinnReferences() => HasAltinnProjectReferences() && HasAltinnPackageReferences();

    public bool HasInheritedAltinnPackageReferences() => AltinnPackageReferences(_directoryBuildProps).Any();

    private bool HasAltinnPackageReferences() =>
        AltinnPackageReferences(_doc).Any() || HasInheritedAltinnPackageReferences();

    private static IEnumerable<XElement> AltinnPackageReferences(XDocument? document) =>
        ProjectFileRewriter.AppPackages.SelectMany(packageId => PackageReferences(document, packageId));

    /// <summary>
    /// The references to an Altinn.App package, including those to its pull request builds
    /// (<c>Altinn.App.Api.Experimental</c>), which the project file upgrade moves to the released package.
    /// </summary>
    private static IEnumerable<XElement> PackageReferences(XDocument? document, string packageId) =>
        (document?.Root?.Elements("ItemGroup").Elements("PackageReference") ?? []).Where(reference =>
            string.Equals(
                ProjectFileRewriter.AppPackageName(reference.Attribute("Include")?.Value),
                packageId,
                StringComparison.Ordinal
            )
        );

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

    private List<XElement> GetAltinnAppCoreElement() => PackageReferences(_doc, "Altinn.App.Core").ToList();

    private List<XElement> GetAltinnAppApiElement() => PackageReferences(_doc, "Altinn.App.Api").ToList();

    /// <summary>
    /// Check that version is &gt;= 8.0.0 and &lt; 9.0.0
    /// </summary>
    /// <param name="version">The version string to check</param>
    /// <returns>True if version is in the supported range, false otherwise</returns>
    private bool SupportedSourceVersion(string? version)
    {
        if (version is null)
        {
            return false;
        }

        if (!VersionRange.TryParse(version, out var range))
        {
            return false;
        }

        if (range.MinVersion?.Major != 8)
        {
            return false;
        }

        // A floating version ("8.*") is bounded to its major version by definition.
        if (range.IsFloating)
        {
            return true;
        }

        // A bare version ("8.11.3", no "[...]"/"(...)" syntax) is a pinned floor, not an
        // open-ended range - NuGet resolves it to that specific version.
        var isExplicitRange = version.StartsWith('[') || version.StartsWith('(');
        if (!isExplicitRange)
        {
            return true;
        }

        // Explicit bracket/range syntax must not admit any version >= 9.0.0
        // (e.g. "[8.0,9.0]", "[8.0,10.0)" and "[8.0,)" are all rejected).
        if (range.MaxVersion is null)
        {
            return false;
        }

        return range.MaxVersion < _nineZero || (range.MaxVersion == _nineZero && !range.IsMaxInclusive);
    }

    private static bool HasMajorVersion(string? version, int major)
    {
        if (version is null || !VersionRange.TryParse(version, out var range))
            return false;

        if (range.MinVersion?.Major != major)
            return false;

        if (range.IsFloating || (!version.StartsWith('[') && !version.StartsWith('(')))
            return true;

        var nextMajor = new NuGetVersion(major + 1, 0, 0);
        return range.MaxVersion is not null
            && (range.MaxVersion < nextMajor || (range.MaxVersion == nextMajor && !range.IsMaxInclusive));
    }
}
