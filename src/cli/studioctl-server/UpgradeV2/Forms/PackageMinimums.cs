using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.UpgradeV2.Forms;

/// <summary>NuGet reports a downgrade when a direct reference is below a dependency's minimum version.</summary>
internal static class PackageMinimums
{
    public static void Raise(
        MigrationRun run,
        OpenFile<ProjectFileDocument> file,
        ProjectFile project,
        IReadOnlyDictionary<string, NuGetVersion> floors,
        int major,
        bool requireExact = false
    )
    {
        if (floors.Count == 0)
            return;

        var write = new ProjectFileWriter(file.Edit);
        foreach (var (id, items) in PackageVersions.GroupOtherPackages(project.References.Packages))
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
                        $"Raised {id} from {single.Version} to {replacement} in {file.Path} to satisfy the v{major} dependency floor.",
                        [new Evidence(file.Path, Symbol: id)]
                    )
                );
                continue;
            }

            if (!requireExact && AlreadyAtOrAbove(items, floor))
                continue;

            run.Report(
                Finding.Manual(
                    "project.checkPackage",
                    $"{id} is a direct dependency of Altinn.App v{major} (requires at least {floor}), and its version in {file.Path} cannot be checked or raised automatically. Ensure it resolves to at least {floor}.",
                    [new Evidence(file.Path, Symbol: id)]
                )
            );
        }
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
