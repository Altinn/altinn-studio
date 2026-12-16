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
            PackageMinimums.Raise(run, file, said, floors, V9Packages.First.Major);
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
}
