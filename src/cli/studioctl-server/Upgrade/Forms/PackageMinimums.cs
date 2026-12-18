using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.Forms;

/// <summary>NuGet reports a downgrade when a direct reference is below a dependency's minimum version.</summary>
internal static class PackageMinimums
{
    public static IReadOnlyList<Finding> Raise(
        AppPath path,
        ProjectFile project,
        ProjectFileWriter write,
        IReadOnlyDictionary<string, NuGetVersion> floors,
        int major,
        bool requireExact = false
    )
    {
        if (floors.Count == 0)
            return [];

        var findings = new List<Finding>();
        foreach (var (id, items) in PackageVersions.GroupOtherPackages(project.References.Packages))
        {
            if (!floors.TryGetValue(id, out var floor))
                continue;

            if (items is [var single] && PackageVersions.TryReadEditable(single, out var current, out var bracketed))
            {
                if (current >= floor)
                    continue;

                var replacement = bracketed ? $"[{floor}]" : floor.ToString();
                write.SetPackageReferenceVersion(id, replacement);
                findings.Add(
                    Finding.Changed(
                        "project.packageRaised",
                        $"Raised {id} from {single.Version} to {replacement} in {path} to satisfy the v{major} dependency floor.",
                        [new Evidence(path, Symbol: id)]
                    )
                );
                continue;
            }

            if (!requireExact && AlreadyAtOrAbove(items, floor))
                continue;

            findings.Add(
                Finding.Manual(
                    "project.checkPackage",
                    $"The v{major} project requires at least {floor} of {id}, and its version in {path} cannot be checked or raised automatically. Ensure it resolves to at least {floor}.",
                    [new Evidence(path, Symbol: id)]
                )
            );
        }
        return findings;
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
