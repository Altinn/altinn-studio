using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>The dependency graph requires a higher version than the one NuGet resolved.</summary>
internal sealed record PackageDowngrade(string PackageId, string RequiredVersion, string CurrentVersion)
    : UpgradeDetail;

internal sealed record RemainingDowngrades(ValueList<PackageDowngrade> Packages) : UpgradeDetail;

internal sealed record RestoreFailure(int ExitCode, string? Diagnostic) : UpgradeDetail;

/// <summary>Raises explicit package references to the floors reported by restore and verifies the result.</summary>
internal sealed class NuGetDowngradeResolver
{
    // Raising one floor can surface another. The final restore verifies the last allowed repair.
    private const int MaxIterations = 5;

    public async Task<MigrationResult> ResolveAsync(
        string projectFolder,
        string projectFile,
        CancellationToken cancellationToken,
        CandidateWriter edits = default
    )
    {
        var log = new MigrationLog();
        var site = UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, projectFile));

        // A project can keep reporting the same downgrade when there is no direct reference to edit.
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var iteration = 0; iteration <= MaxIterations; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var restore = await DotnetRestore.CheckDependencies(projectFolder, projectFile, edits, cancellationToken);
            var pending = restore.Downgrades.Where(d => attempted.Add($"{d.PackageId}@{d.RequiredVersion}")).ToList();
            if (pending.Count == 0)
            {
                // A failed restore cannot establish that the dependency graph is clean.
                if (restore.Failure is { } failure)
                    log.Add(UpgradeFinding.Manual("project.restoreFailed", failure, site.Path, [site]));
                break;
            }

            if (iteration == MaxIterations)
            {
                log.Add(
                    UpgradeFinding.Manual(
                        "project.remainingDowngrades",
                        new RemainingDowngrades([.. pending]),
                        site.Path,
                        [site]
                    )
                );
                break;
            }

            // Keep the first spelling of each ID and the last reported floor, in restore order.
            var floors = pending
                .GroupBy(d => d.PackageId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last() with { PackageId = group.Key })
                .ToArray();
            var versions = floors.ToDictionary(
                d => d.PackageId,
                d => d.RequiredVersion,
                StringComparer.OrdinalIgnoreCase
            );
            var rewriter = new ProjectFileRewriter(projectFile, edits: edits);
            var updated = await rewriter.SetPackageReferenceVersions(versions);
            foreach (var floor in floors)
            {
                var finding = updated.Contains(floor.PackageId)
                    ? UpgradeFinding.Changed("project.packageRaised", floor, floor.PackageId, [site]) with
                    {
                        Severity = UpgradeSeverity.Review,
                    }
                    : UpgradeFinding.Manual("project.addPackage", floor, floor.PackageId, [site]);
                log.Add(finding);
            }
        }

        return log.Result;
    }
}
