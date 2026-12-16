using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Raises direct package references in the app project that are pinned below the versions the target v9
/// <c>Altinn.App.Api</c> and <c>Altinn.App.Core</c> manifests ask for directly on <c>net11.0</c>.
/// </summary>
/// <remarks>
/// NuGet treats a direct package reference below a transitive dependency's minimum version as a downgrade (NU1605).
/// Only the direct dependencies of the two app library packages are checked here; deeper transitive floors are left
/// for restore.
/// </remarks>
internal sealed class PackageFloors : IMigration
{
    public string Id => "project.packageFloors";
    public string Name => "Package dependency floors";
    public string CleanMessage => $"No package references below the v{V9Packages.First.Major} dependency floors";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var packages = migration.Needs(V9Packages.Value);
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } file)
                return;

            var published = run.Get(packages);
            if (published is null || V9Packages.Target(published) is not { } target)
                return;

            var said = ProjectFile.Read(file.Document);
            var floors = DirectFloors(published, target, said);
            if (floors.Count == 0)
                return;

            var write = new ProjectFileWriter(file.Edit);
            foreach (var (id, items) in PackageVersions.GroupOtherPackages(said.References.Packages))
            {
                if (!floors.TryGetValue(id, out var floor))
                    continue;

                if (
                    items is [var single]
                    && single.Operation == ProjectReferenceItems.Operation.Include
                    && !single.Conditional
                    && single.VersionOverride is null
                    && PackageVersions.TryParseExact(single.Version, out var current, out var bracketed)
                )
                {
                    if (current >= floor)
                        continue;

                    var replacement = bracketed ? $"[{floor}]" : floor.ToString();
                    write.SetPackageReferenceVersion(id, replacement);
                    run.Report(
                        Finding.Changed(
                            "project.packageRaised",
                            $"Raised {id} from {single.Version} to {replacement} in {file.Path} to satisfy the v{V9Packages.First.Major} dependency floor.",
                            [new Evidence(file.Path, Symbol: id)]
                        )
                    );
                    continue;
                }

                if (AlreadyAtOrAbove(items, floor))
                    continue;

                run.Report(
                    Finding.Manual(
                        "project.checkPackage",
                        $"{id} is a direct dependency of Altinn.App v{V9Packages.First.Major} (requires at least {floor}), and its version in {file.Path} cannot be checked or raised automatically. Ensure it resolves to at least {floor}.",
                        [new Evidence(file.Path, Symbol: id)]
                    )
                );
            }
        });
    }

    private static Dictionary<string, NuGetVersion> DirectFloors(
        PublishedPackages published,
        NuGetVersion target,
        ProjectFile project
    )
    {
        var floors = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var libraryId in V9Packages.AppLibrary)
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
                    V9Packages.IsAppLibrary(needed.Id)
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

    private static bool AlreadyAtOrAbove(List<ProjectReferenceItems.Item> items, NuGetVersion floor) =>
        items.All(item =>
            item.Operation == ProjectReferenceItems.Operation.Include
            && item.VersionOverride is null
            && !string.IsNullOrWhiteSpace(item.Version)
            && VersionRange.TryParse(item.Version.Trim(), out var range)
            && range.HasLowerBound
            && range.MinVersion is { } min
            && min >= floor
        );
}
