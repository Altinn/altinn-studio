using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves referenced packages that depend on <c>Altinn.App.Core</c> or <c>Altinn.App.Api</c> from a version built for
/// an older app library to the lowest published version built for v9 and compatible with the chosen target.
/// </summary>
/// <remarks>
/// A package built for v8 often asks NuGet only for <c>Altinn.App.Core</c> 8.0.0 or later, so the app builds on v9
/// and then fails at startup with a <c>TypeLoadException</c> when ASP.NET loads types that implement v8 interfaces.
/// </remarks>
internal sealed class PackagesForV9 : IMigration
{
    public string Id => "project.packagesForV9";
    public string Name => "Packages built for v9";
    public string CleanMessage => "No referenced packages built for an older Altinn.App";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var packages = migration.Needs(V9Packages.Value);
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } file)
                return;

            var said = ProjectFile.Read(file.Document);
            var referenced = GroupReferencedPackages(said.References.Packages);
            if (referenced.Count == 0)
                return;

            var published = run.Get(packages);
            var target = published is not null ? V9Packages.Target(published) : null;
            var write = new ProjectFileWriter(file.Edit);

            foreach (var (id, items) in referenced)
            {
                var package = published?.Find(id);
                if (package is null)
                {
                    run.Report(
                        Finding.Warning(
                            "project.packageNotChecked",
                            $"Could not check whether {id} is built for v{V9Packages.First.Major} of the app library because its versions are not known from the package sources.",
                            [new Evidence(file.Path, Symbol: id)]
                        )
                    );
                    continue;
                }

                if (!package.Versions.Any(DependsOnAppLibrary))
                    continue;

                if (!TryReadEditableReference(items, out var item, out var currentVersion))
                {
                    run.Report(
                        Finding.Manual(
                            "project.packageVersionNotEditable",
                            $"{id} depends on Altinn.App, and its version in {file.Path} cannot be checked or changed automatically. Update it to a version built for Altinn.App v{V9Packages.First.Major} manually.",
                            [new Evidence(file.Path, Symbol: id)]
                        )
                    );
                    continue;
                }

                var currentPublished = package.Find(currentVersion);
                if (currentPublished is null)
                {
                    run.Report(
                        Finding.Warning(
                            "project.packageNotChecked",
                            $"Could not check whether {id} {currentVersion} is built for v{V9Packages.First.Major} of the app library because that version is not published on the package sources.",
                            [new Evidence(file.Path, Symbol: id)]
                        )
                    );
                    continue;
                }

                if (!IsBuiltForOlderAppLibrary(currentPublished))
                    continue;

                if (target is null)
                {
                    run.Report(
                        Finding.Warning(
                            "project.packageNotChecked",
                            $"Could not choose a v{V9Packages.First.Major} version of {id} because the target version of Altinn.App is not known.",
                            [new Evidence(file.Path, Symbol: id)]
                        )
                    );
                    continue;
                }

                var replacement = package
                    .Versions.Where(candidate => candidate.Version >= currentVersion && IsBuiltForV9(candidate, target))
                    .OrderBy(candidate => candidate.Version)
                    .FirstOrDefault();
                if (replacement is null)
                {
                    run.Report(
                        Finding.Manual(
                            "project.noPackageForV9",
                            $"{id} {item.Version} is built for an older Altinn.App and may fail at startup on v{V9Packages.First.Major}, but the package sources publish no version of it built for Altinn.App {target}. Upgrade it when one is published, or remove it.",
                            [new Evidence(file.Path, Symbol: id)]
                        )
                    );
                    continue;
                }

                var next = replacement.Version.ToString();
                write.SetPackageReferenceVersion(id, next);
                run.Report(
                    Finding.Changed(
                        "project.packageForV9",
                        $"Moved {id} from {item.Version} to {next} in {file.Path}, because {item.Version} was built for an older Altinn.App.",
                        [new Evidence(file.Path, Symbol: id)]
                    )
                );
            }
        });
    }

    private static List<(string Id, List<ProjectReferenceItems.Item> Items)> GroupReferencedPackages(
        IReadOnlyList<ProjectReferenceItems.Item> items
    )
    {
        var byId = new Dictionary<string, (string Id, List<ProjectReferenceItems.Item> Items)>(
            StringComparer.OrdinalIgnoreCase
        );
        var order = new List<string>();
        foreach (var item in items)
        {
            if (
                V9Packages.IsAppLibrary(item.Name)
                || item.Name.Contains('$', StringComparison.Ordinal)
                || item.Name.Contains(';', StringComparison.Ordinal)
            )
                continue;

            if (!byId.TryGetValue(item.Name, out var entry))
            {
                entry = (item.Name, []);
                byId.Add(item.Name, entry);
                order.Add(item.Name);
            }

            entry.Items.Add(item);
        }

        return
        [
            .. order
                .Select(name => byId[name])
                .Where(entry => entry.Items.Any(item => item.Operation == ProjectReferenceItems.Operation.Include)),
        ];
    }

    private static bool TryReadEditableReference(
        List<ProjectReferenceItems.Item> items,
        out ProjectReferenceItems.Item reference,
        out NuGetVersion version
    )
    {
        if (
            items is [var single]
            && single.Operation == ProjectReferenceItems.Operation.Include
            && !single.Conditional
            && single.VersionOverride is null
            && PackageVersions.TryParseExact(single.Version, out var parsed, out _)
        )
        {
            reference = single;
            version = parsed;
            return true;
        }

        reference = items[0];
        version = V9Packages.First;
        return false;
    }

    private static bool DependsOnAppLibrary(PublishedVersion version) =>
        V9Packages.AppLibrary.Any(id => version.Accepts(id).Any());

    private static IReadOnlyList<VersionRange> AppLibraryRanges(PublishedVersion version)
    {
        if (PackageVersions.SelectNeeds(version, ProjectFramework.TargetFramework) is not { } needs)
            return [];
        return [.. needs.Packages.Where(dep => V9Packages.IsAppLibrary(dep.Id)).Select(dep => dep.Versions)];
    }

    private static bool IsBuiltForOlderAppLibrary(PublishedVersion version)
    {
        var ranges = AppLibraryRanges(version);
        if (ranges.Count == 0)
            ranges = [.. V9Packages.AppLibrary.SelectMany(version.Accepts)];
        return ranges.Count > 0 && ranges.Any(range => !range.HasLowerBound || range.MinVersion < V9Packages.First);
    }

    private static bool IsBuiltForV9(PublishedVersion candidate, NuGetVersion target)
    {
        var ranges = AppLibraryRanges(candidate);
        return ranges.Count > 0
            && ranges.All(range =>
                range.HasLowerBound
                && range.MinVersion.Major == V9Packages.First.Major
                && range.MinVersion >= V9Packages.First
                && range.Satisfies(target)
            );
    }
}
