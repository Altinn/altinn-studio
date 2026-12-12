using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>An Altinn.App package that a project references, with a version NuGet reads.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record FormsAppLibrary
{
    private FormsAppLibrary(string name, string version, PackageVersionRange versions)
    {
        Name = name;
        Version = version;
        Versions = versions;
    }

    /// <summary>The API package, present in every generation of the library.</summary>
    public const string ApiPackageName = "Altinn.App.Api";

    /// <summary>The Core package which the API package also references from v7.</summary>
    public const string CorePackageName = "Altinn.App.Core";

    /// <summary>The Altinn.App packages, in the order an app's package is chosen from.</summary>
    public static IReadOnlyList<string> PackageNames { get; } =
    [ApiPackageName, ApiPackageName + ExperimentalSuffix, CorePackageName, CorePackageName + ExperimentalSuffix];

    /// <summary>
    /// The packages that a version of the Altinn.App libraries is published as, <c>Altinn.App.Api</c> first, which
    /// every version has. A version has those that existed then: <c>Altinn.App.Common</c> and
    /// <c>Altinn.App.PlatformServices</c> until v7, <c>Altinn.App.Core</c> from v7 and <c>Altinn.App.Clients.Fiks</c>
    /// in v8. Each carries the assembly of its name, also in a build of a pull request.
    /// </summary>
    public static IReadOnlyList<string> LibraryPackageNames { get; } =
    [ApiPackageName, CorePackageName, "Altinn.App.Clients.Fiks", "Altinn.App.Common", "Altinn.App.PlatformServices"];

    /// <summary>
    /// What a build of a pull request adds to the name of each package it publishes, as in
    /// <c>Altinn.App.Api.Experimental</c>. Its versions name the pull request, such as <c>8.7.0-pr.1973.name.hash</c>.
    /// </summary>
    public const string ExperimentalSuffix = ".Experimental";

    /// <summary>The package, such as <c>Altinn.App.Api</c> or <c>Altinn.App.Core.Experimental</c>.</summary>
    public string Name { get; }

    /// <summary>Whether the package is from a build of a pull request. See <see cref="ExperimentalSuffix"/>.</summary>
    public bool IsExperimental => Name.EndsWith(ExperimentalSuffix, StringComparison.Ordinal);

    /// <summary>
    /// The packages of the version this package belongs to: <see cref="LibraryPackageNames"/>, with
    /// <see cref="ExperimentalSuffix"/> when <see cref="IsExperimental"/>.
    /// </summary>
    public IReadOnlyList<string> VersionPackageNames
    {
        get
        {
            if (!IsExperimental)
            {
                return LibraryPackageNames;
            }

            var names = new List<string>(LibraryPackageNames.Count);
            foreach (string name in LibraryPackageNames)
            {
                names.Add(name + ExperimentalSuffix);
            }

            return names;
        }
    }

    /// <summary>The version, as <see cref="PackageReference.Version"/> gives it.</summary>
    public string Version { get; }

    /// <summary>
    /// The major shared by every allowed version, or <c>null</c> when more than one is possible. For example,
    /// <c>8.*</c> stays on v8, but <c>[8,9)</c> admits a v9 pre-release.
    /// </summary>
    public int? Major => Versions.SingleMajor;

    /// <summary>
    /// The first major the range names, or <c>null</c> when it has no lower bound. Useful for indexing declarations.
    /// Use <see cref="Major"/> to decide which library rules apply.
    /// </summary>
    public int? LowestMajor => Versions.Lowest?.Major;

    /// <summary>
    /// The major targeted by a conventional package declaration, including ranges ending just before the next stable
    /// major. An upgrade that accepts <c>[8,9)</c> can use this to recognize its starting version. The declared
    /// interval alone cannot exclude pre-releases of v9. See <see cref="Major"/>.
    /// </summary>
    public int? TargetMajor => Versions.TargetMajor;

    /// <summary>
    /// The one version the reference gives, as NuGet writes it, such as <c>8.11.0</c> for <c>8.11</c> or
    /// <c>[08.11.0.0]</c>, or <c>null</c> when it can give more, as <c>8.*</c> or <c>[8.0.0,9.0.0)</c> can.
    /// </summary>
    public SemanticVersion? SemanticVersion => Versions.Exact;

    /// <summary>The versions the reference can give.</summary>
    internal PackageVersionRange Versions { get; }

    /// <summary>
    /// Reads a reference to one of <see cref="PackageNames"/> whose version NuGet reads: an exact version, a range in
    /// brackets or a floating version. A reference to any other package is not an Altinn.App package, whatever its
    /// version.
    /// </summary>
    public static bool TryParse(PackageReference reference, [NotNullWhen(true)] out FormsAppLibrary? package)
    {
        package =
            FindName(reference.Name) is { } name
            && reference.Version is { } version
            && PackageVersionRange.Read(version) is { } versions
                ? new FormsAppLibrary(name, version, versions)
                : null;
        return package is not null;
    }

    /// <summary>
    /// Whether an assembly is one of the Altinn.App libraries', of any version: its name is one of
    /// <see cref="LibraryPackageNames"/>. Assembly names are compared exactly.
    /// </summary>
    public static bool IsLibraryAssembly(string? name)
    {
        foreach (string package in LibraryPackageNames)
        {
            if (string.Equals(package, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the name in <see cref="PackageNames"/> that a package ID is, in that casing, or <c>null</c> when the ID
    /// is not an Altinn.App package. NuGet compares package IDs without regard to case.
    /// </summary>
    internal static string? FindName(string packageId)
    {
        foreach (string name in PackageNames)
        {
            if (string.Equals(name, packageId, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return null;
    }
}
