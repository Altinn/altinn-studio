using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal sealed record PackageChoice(Finding Finding, PackageMove? Move = null)
{
    // The upgraded app needs the newer handler APIs. A dependency already built for v9
    // can still accept that target even if its supported range starts earlier.
    private static readonly NuGetVersion _firstCompatible = NuGetVersion.Parse("9.0.0-preview.10");

    public static PackageChoice Unknown(AppPath path, string id) =>
        new(
            Finding.Warning(
                "project.packageNotChecked",
                $"Could not check whether {id} is built for v{V9Packages.First.Major} of the app library because its versions are not known from the package sources.",
                [new Evidence(path, Symbol: id)]
            )
        );

    public static PackageChoice? For(
        AppPath path,
        string id,
        List<ProjectReferenceItems.Item> items,
        PublishedPackage? package,
        NuGetVersion? target
    )
    {
        if (package is null)
            return Unknown(path, id);

        if (!package.Versions.Any(DependsOnAppLibrary))
            return null;

        if (
            items is not [{ Version: { } from } item]
            || !PackageVersions.TryReadEditable(item, out var currentVersion, out _)
        )
            return new PackageChoice(
                Finding.Manual(
                    "project.packageVersionNotEditable",
                    $"{id} depends on Altinn.App, and its version in {path} cannot be checked or changed automatically. Update it to a version built for Altinn.App v{V9Packages.First.Major} manually.",
                    [new Evidence(path, Symbol: id)]
                )
            );

        var current = package.Find(currentVersion);
        if (current is null)
            return new PackageChoice(
                Finding.Warning(
                    "project.packageNotChecked",
                    $"Could not check whether {id} {currentVersion} is built for v{V9Packages.First.Major} of the app library because that version is not published on the package sources.",
                    [new Evidence(path, Symbol: id)]
                )
            );

        if (!IsBuiltForOlderAppLibrary(current))
            return null;

        if (target is null)
            return new PackageChoice(
                Finding.Warning(
                    "project.packageNotChecked",
                    $"Could not choose a v{V9Packages.First.Major} version of {id} because the target version of Altinn.App is not known.",
                    [new Evidence(path, Symbol: id)]
                )
            );

        var replacement = package
            .Versions.Where(candidate =>
                candidate.Listed && candidate.Version >= currentVersion && IsBuiltForV9(candidate, target)
            )
            .OrderBy(candidate => candidate.Version)
            .FirstOrDefault();
        if (replacement is null)
            return new PackageChoice(
                Finding.Manual(
                    "project.noPackageForV9",
                    $"{id} {item.Version} is built for an older Altinn.App and may fail at startup on v{V9Packages.First.Major}, but the package sources publish no version of it built for Altinn.App {target}. Upgrade it when one is published, or remove it.",
                    [new Evidence(path, Symbol: id)]
                )
            );

        var move = new PackageMove(id, from, replacement.Version.ToString());
        return new PackageChoice(
            Finding.Changed(
                "project.packageForV9",
                $"Moved {id} from {move.From} to {move.To} in {path}, because {move.From} was built for an older Altinn.App.",
                [new Evidence(path, Symbol: id)]
            ),
            move
        );
    }

    /// <summary>
    /// The Fiks client at the version of the app library. An earlier v9 version also satisfies NuGet, but only the two
    /// of one release are built and tested together.
    /// </summary>
    public static PackageChoice? ForFiksClient(
        AppPath path,
        List<ProjectReferenceItems.Item> items,
        PublishedPackage? package,
        NuGetVersion? target
    )
    {
        var id = items[0].Name;
        if (package is null || target is null)
            return Unknown(path, id);

        if (items is not [{ Version: { } from } item] || !PackageVersions.TryReadEditable(item, out var current, out _))
            return new PackageChoice(
                Finding.Manual(
                    "project.packageVersionNotEditable",
                    $"{id} is released with Altinn.App, and its version in {path} cannot be changed automatically. Set it to {target} manually, the version of Altinn.App.",
                    [new Evidence(path, Symbol: id)]
                )
            );

        if (current >= target && !V9Packages.IsPullRequestBuild(id))
            return null;

        if (package.Find(target) is null)
            return new PackageChoice(
                Finding.Manual(
                    "project.noPackageForV9",
                    $"{id} {item.Version} must be the same version as Altinn.App, but the package sources do not publish {V9Packages.FiksClient} {target}. Upgrade it when it is published, or remove it.",
                    [new Evidence(path, Symbol: id)]
                )
            );

        var move = V9Packages.MoveTo(id, from, target);
        return new PackageChoice(V9Packages.Moved(path, move, "project.packageForV9"), move);
    }

    private static bool DependsOnAppLibrary(PublishedVersion version) =>
        V9Packages.AppLibrary.Any(id => version.Accepts(id).Any());

    private static IReadOnlyList<VersionRange>? AppLibraryRanges(PublishedVersion version)
    {
        if (PackageVersions.SelectNeeds(version, V9Framework.Base) is not { } needs)
            return null;
        return [.. needs.Packages.Where(dep => V9Packages.IsAppLibrary(dep.Id)).Select(dep => dep.Versions)];
    }

    private static bool IsBuiltForOlderAppLibrary(PublishedVersion version)
    {
        var ranges = AppLibraryRanges(version) ?? [.. V9Packages.AppLibrary.SelectMany(version.Accepts)];
        return ranges.Count > 0 && ranges.Any(range => !range.HasLowerBound || range.MinVersion < _firstCompatible);
    }

    private static bool IsBuiltForV9(PublishedVersion candidate, NuGetVersion target)
    {
        var ranges = AppLibraryRanges(candidate);
        return ranges is { Count: > 0 }
            && ranges.All(range =>
                range.HasLowerBound
                && range.MinVersion.Major == V9Packages.First.Major
                && range.MinVersion >= _firstCompatible
                && range.Satisfies(target)
            );
    }
}
