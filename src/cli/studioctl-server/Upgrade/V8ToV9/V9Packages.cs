using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>The published versions to move to and what NuGet resolves with those choices.</summary>
internal sealed record V9Packages(PublishedPackages Published, IReadOnlyDictionary<string, NuGetVersion> Minimums)
{
    public const string Id = "project.packages";
    public const string Swashbuckle = "Swashbuckle.AspNetCore";
    public const string LoggingDebug = "Microsoft.Extensions.Logging.Debug";

    /// <summary>The two packages of the app library, which an app moves together.</summary>
    public static readonly ValueList<string> AppLibrary =
    [
        FormsAppLibrary.ApiPackageName,
        FormsAppLibrary.CorePackageName,
    ];

    /// <summary>The first version of v9 that an app can be moved to.</summary>
    public static readonly NuGetVersion First = NuGetVersion.Parse("9.0.0-preview.18");

    public static readonly Derived<V9Packages> Value = Derived.ByTools<V9Packages>(Id, "Package versions", Read);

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

    private static async Task<V9Packages?> Read(DerivedRun run, AppFolder folder)
    {
        var path = AppPath.Parse(AppPaths.Project);
        var sources = new PackageSources(await Dotnet.PackageSources(folder, path, run.Token));
        var document =
            folder.Read(path) is { } bytes && ProjectFileDocument.TryParse(bytes, out var project, out _)
                ? project
                : null;
        var referenced = document is null
            ? []
            : ProjectFile
                .Read(document)
                .References.Packages.Where(item => item.Operation == ProjectReferenceItems.Operation.Include)
                .Select(item => item.Name)
                .Where(name => !name.Contains('$', StringComparison.Ordinal));
        var packages = new List<PublishedPackage>();
        foreach (var id in AppLibrary.Concat(referenced).Distinct(StringComparer.OrdinalIgnoreCase))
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
        var published = new PublishedPackages(packages);
        if (document is null || Target(published) is not { } target)
            return new V9Packages(published, new Dictionary<string, NuGetVersion>());

        folder.Write(path, ForRestore(document, published, target));
        var restore = await Dotnet.Restore(folder, path, run.Token);
        return new V9Packages(published, restore.Minimums);
    }

    // A direct pin wins over a transitive dependency in NuGet. Move the pins we already know about first,
    // so the graph includes the requirements of their new versions.
    internal static TextContent ForRestore(
        ProjectFileDocument document,
        PublishedPackages published,
        NuGetVersion target
    )
    {
        var project = ProjectFile.Read(document);
        var edit = document.Edit();
        var write = new ProjectFileWriter(edit);
        var framework = project.Properties.FirstOrDefault(property =>
            property.Name.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase)
        );
        if (framework is not null && ProjectFramework.ReadFramework(framework.Value) is { } current)
            write.SetProperty("TargetFramework", ProjectFramework.TargetFramework + current.Platform);
        write.RemovePackageReference(Swashbuckle);
        write.RemovePackageReference(LoggingDebug);

        foreach (var item in project.References.Packages.Where(item => IsAppLibrary(item.Name)))
        {
            if (PackageVersions.TryReadEditable(item, out var version, out _) && version < target)
                write.SetPackageReferenceVersion(item.Name, target.ToString());
        }

        var direct = DirectFloors(published, target, project);
        foreach (var (id, items) in PackageVersions.GroupOtherPackages(project.References.Packages))
        {
            if (items is not [var item] || !PackageVersions.TryReadEditable(item, out var version, out var bracketed))
                continue;

            var original = version;
            if (
                published.Find(id) is { } package
                && package.Find(version) is { } installed
                && PackagesForV9.IsBuiltForOlderAppLibrary(installed)
                && PackagesForV9.Replacement(package, version, target) is { } replacement
            )
            {
                version = replacement.Version;
                bracketed = false;
            }

            if (direct.TryGetValue(id, out var floor) && version < floor)
                version = floor;
            if (version > original)
                write.SetPackageReferenceVersion(id, bracketed ? $"[{version}]" : version.ToString());
        }
        return edit.ToContent();
    }

    private static Dictionary<string, NuGetVersion> DirectFloors(
        PublishedPackages published,
        NuGetVersion target,
        ProjectFile project
    )
    {
        var floors = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var libraryId in AppLibrary)
        {
            var reference = project.References.Packages.FirstOrDefault(item =>
                string.Equals(item.Name, libraryId, StringComparison.OrdinalIgnoreCase)
            );
            var version =
                PackageVersions.TryParseExact(reference?.Version, out var current, out _) && current > target
                    ? current
                    : target;
            if (
                published.Find(libraryId)?.Find(version) is not { } libraryVersion
                || PackageVersions.SelectNeeds(libraryVersion, ProjectFramework.TargetFramework) is not { } needs
            )
                continue;

            foreach (var needed in needs.Packages)
            {
                if (
                    IsAppLibrary(needed.Id)
                    || !needed.Versions.HasLowerBound
                    || !needed.Versions.IsMinInclusive
                    || needed.Versions.MinVersion is not { } min
                )
                    continue;

                if (!floors.TryGetValue(needed.Id, out var existing) || min > existing)
                    floors[needed.Id] = min;
            }
        }

        return floors;
    }
}
