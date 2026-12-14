using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Restore can succeed without resolving an API package, for example when an item was inactive.</summary>
internal sealed record DependencyResolution(MigrationResult Result, RestoredApi? Api, bool Restored);

/// <summary>Raises explicit package references to the floors reported by restore and verifies the result.</summary>
internal sealed class NuGetDowngradeResolver(PackageTarget.Available target)
{
    // Raising one floor can surface another. The final restore verifies the last allowed repair.
    private const int MaxIterations = 5;

    public async Task<DependencyResolution> Resolve(
        string projectFolder,
        string projectFile,
        Action<IReadOnlyList<WorkspaceEdit>> flushEdits,
        Action<string, byte[]?, byte[]> recordExternalWrite,
        CancellationToken cancellationToken
    )
    {
        var builder = new MigrationResultBuilder();
        var site = UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, projectFile));

        // A project can keep reporting the same downgrade when there is no direct reference to edit.
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var restored = false;

        for (var iteration = 0; iteration <= MaxIterations; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var restore = await DotnetRestore.CheckDependencies(
                projectFolder,
                projectFile,
                recordExternalWrite,
                cancellationToken
            );
            var pending = RequiredFloors(restore.Downgrades)
                .Where(d => attempted.Add($"{d.PackageId}@{d.RequiredVersion}"))
                .ToList();
            if (pending.Count == 0)
            {
                // A failed restore cannot establish that the dependency graph is clean.
                if (restore.Failure is { } failure)
                    builder.Findings.Add(
                        UpgradeFinding.Manual(
                            "project.restoreFailed",
                            $"Could not complete dotnet restore (exit code {failure.ExitCode})"
                                + (failure.Diagnostic is null ? "." : $": {failure.Diagnostic}"),
                            [site]
                        )
                    );
                else
                    restored = true;
                break;
            }

            // A dependency diagnostic cannot choose a different app major for this migration.
            if (iteration == MaxIterations || restore.Downgrades.Any(ChangesTargetMajor))
            {
                builder.Findings.Add(
                    UpgradeFinding.Manual(
                        "project.remainingDowngrades",
                        "Package downgrades remain after the last repair. Check the project's dependencies.",
                        [site]
                    )
                );
                break;
            }

            var rewriter = new ProjectFileRewriter(projectFile);
            foreach (var floor in pending)
            {
                var finding = rewriter.RaisePackageVersion(floor.PackageId, floor.RequiredVersion) switch
                {
                    ProjectFileRewriter.PackageRepair.Raised => UpgradeFinding.Warning(
                        "project.packageRaised",
                        $"Raised {floor.PackageId} to {floor.RequiredVersion} to satisfy the v9 dependency floor.",
                        [site]
                    ),
                    ProjectFileRewriter.PackageRepair.MissingReference => UpgradeFinding.Manual(
                        "project.addPackage",
                        $"{floor.PackageId} is resolved below the v9 floor {floor.RequiredVersion} but has no explicit "
                            + $"PackageReference to raise. Add <PackageReference Include=\"{floor.PackageId}\" "
                            + $"Version=\"{floor.RequiredVersion}\" /> manually.",
                        [site]
                    ),
                    _ => UpgradeFinding.Manual(
                        "project.checkPackage",
                        $"NuGet resolved {floor.PackageId} {floor.CurrentVersion}. Check which reference supplies the version and raise it to at least {floor.RequiredVersion}.",
                        [site]
                    ),
                };
                builder.Findings.Add(finding);
            }
            // The next restore must see this iteration's package versions.
            flushEdits(rewriter.PlanEdits(cancellationToken));
        }

        var result = builder.Build();
        var api = result.Status == MigrationStatus.Completed ? RestoredApi.Read(projectFile, target) : null;
        return new DependencyResolution(result, api, restored);
    }

    // Different dependency paths can report different floors. NuGet version order matters
    // for both numeric components and prereleases. Preserve the first spelling of the ID.
    internal static IEnumerable<PackageDowngrade> RequiredFloors(IEnumerable<PackageDowngrade> downgrades) =>
        downgrades
            .GroupBy(d => d.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
                group.OrderByDescending(d => NuGetVersion.Parse(d.RequiredVersion)).First() with
                {
                    PackageId = group.Key,
                }
            );

    private bool ChangesTargetMajor(PackageDowngrade downgrade) =>
        AltinnPackageReferences.PackageName(downgrade.PackageId) is { } name
        && (
            !FormsAppLibrary.TryParse(new PackageReference(name, downgrade.RequiredVersion), out var package)
            || package.Major != target.Version.Major
        );
}
