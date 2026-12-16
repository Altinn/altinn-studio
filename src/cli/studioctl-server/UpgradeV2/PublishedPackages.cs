using Altinn.Studio.Common.Domain;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>
/// What the app's package sources say about a set of packages: the versions of each that are published, and what
/// each version needs. A package that was not asked about, or that no source could be read for, is not known.
/// </summary>
internal sealed class PublishedPackages
{
    private readonly Dictionary<string, PublishedPackage> _packages;

    public PublishedPackages(IEnumerable<PublishedPackage> packages) =>
        _packages = packages.ToDictionary(package => package.Id, StringComparer.OrdinalIgnoreCase);

    /// <summary>The package, or <c>null</c> when it is not known.</summary>
    public PublishedPackage? Find(string id) => _packages.GetValueOrDefault(id);
}

/// <summary>A package and all its published versions, including unlisted ones, lowest first.</summary>
internal sealed record PublishedPackage(string Id, ValueList<PublishedVersion> Versions)
{
    /// <summary>The version, or <c>null</c> when it is not published.</summary>
    public PublishedVersion? Find(NuGetVersion version) =>
        Versions.FirstOrDefault(published => published.Version == version);
}

/// <summary>
/// An unlisted version can still be installed. Its dependencies matter, but the upgrade never chooses it as a target.
/// </summary>
internal sealed record PublishedVersion(NuGetVersion Version, ValueList<PackageNeeds> Needs, bool Listed = true)
{
    /// <summary>
    /// The versions of another package this one accepts, whatever framework it is used from, or nothing when it
    /// does not depend on that package.
    /// </summary>
    public IEnumerable<VersionRange> Accepts(string id) =>
        Needs
            .SelectMany(needs => needs.Packages)
            .Where(needed => string.Equals(needed.Id, id, StringComparison.OrdinalIgnoreCase))
            .Select(needed => needed.Versions);
}

/// <summary>What a version of a package needs when it is used from a framework.</summary>
/// <param name="Framework">The framework as a package names it, such as <c>net8.0</c>. Empty for any framework.</param>
/// <param name="Packages">The packages it depends on.</param>
internal sealed record PackageNeeds(string Framework, ValueList<NeededPackage> Packages);

/// <summary>A package that another depends on, and the versions of it that it accepts.</summary>
internal sealed record NeededPackage(string Id, VersionRange Versions);
