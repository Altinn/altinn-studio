using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// What the app's package sources say about the app library and about every package the app's project references:
/// which versions there are, and which version of the app library each is built for. The migrations that move the
/// project to v9 work from this, so none of them has to try a restore to find out.
/// </summary>
internal static class V9Packages
{
    public const string Id = "project.packages";

    /// <summary>The two packages of the app library, which an app moves together.</summary>
    public static readonly ValueList<string> AppLibrary =
    [
        FormsAppLibrary.ApiPackageName,
        FormsAppLibrary.CorePackageName,
    ];

    /// <summary>The first version of v9 that an app can be moved to.</summary>
    public static readonly NuGetVersion First = NuGetVersion.Parse("9.0.0-preview.18");

    public static readonly Derived<PublishedPackages> Value = Derived.ByTools<PublishedPackages>(
        Id,
        "Package versions",
        Read
    );

    /// <summary>Whether a package ID is one of the two packages of the app library.</summary>
    public static bool IsAppLibrary(string id) =>
        AppLibrary.Any(library => string.Equals(library, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The version of the app library to move to: the newest listed for both packages in v9, a release before a
    /// prerelease. <c>null</c> when the sources have none, or one of the packages is not known.
    /// </summary>
    public static NuGetVersion? Target(PublishedPackages packages)
    {
        IEnumerable<NuGetVersion>? shared = null;
        foreach (var id in AppLibrary)
        {
            if (packages.Find(id) is not { } package)
                return null;
            var versions = package.Versions.Where(version => version.Listed).Select(version => version.Version);
            shared = shared is null ? versions : shared.Intersect(versions);
        }

        return (shared ?? [])
            .Where(version => version.Major == First.Major && version >= First)
            .OrderBy(version => version.IsPrerelease)
            .ThenByDescending(version => version)
            .FirstOrDefault();
    }

    private static async Task<PublishedPackages?> Read(DerivedRun run, AppFolder folder)
    {
        var sources = new PackageSources(
            await Dotnet.PackageSources(folder, AppPath.Parse(AppPaths.Project), run.Token)
        );
        var packages = new List<PublishedPackage>();
        foreach (var id in AppLibrary.Concat(Referenced(folder)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (package, unread) = await sources.Read(id, run.Token);
            if (package is not null)
                packages.Add(package);
            else if (unread.Count > 0)
                run.Report(
                    Finding.Warning(
                        "project.packageNotRead",
                        $"Could not read {id} from the app's package sources ({string.Join("; ", unread)}). The upgrade does not know which versions of it there are."
                    )
                );
        }
        return new PublishedPackages(packages);
    }

    // The packages the app's project references by name. A project that cannot be read references none here, and
    // the migrations that edit it say that it cannot be read.
    private static IEnumerable<string> Referenced(AppFolder folder)
    {
        if (
            folder.Read(AppPath.Parse(AppPaths.Project)) is not { } project
            || !ProjectFileDocument.TryParse(project, out var document, out _)
        )
            return [];
        return ProjectFile
            .Read(document)
            .References.Packages.Where(item => item.Operation == ProjectReferenceItems.Operation.Include)
            .Select(item => item.Name)
            .Where(name => !name.Contains('$', StringComparison.Ordinal));
    }
}
