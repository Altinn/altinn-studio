using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Moves Altinn.Codelists to the major version the app moves Altinn.App to. Nothing else stops a v8 release of it from
/// staying: it asks NuGet only for Altinn.App.Core 8.0.0 or later, and the app builds, since the app's own code does
/// not implement what v9 changed. The app then stops at startup with a <c>TypeLoadException</c>, when ASP.NET loads the
/// package's option providers, which lack the <c>GetAppOptions</c> that v9 added to <c>IAppOptionsProvider</c>.
/// </summary>
internal static class CodelistsPackageMigration
{
    internal const string PackageId = "Altinn.Codelists";

    private static readonly UpgradeEvidence _project = UpgradeEvidence.File(AppPaths.Project);

    /// <param name="projectFile">The app's project file.</param>
    /// <param name="targetMajorVersion">The major version of Altinn.App the app moves to.</param>
    /// <param name="publishedVersions">The versions of a package in the app's NuGet sources. Asked only when needed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<MigrationResult> Migrate(
        string projectFile,
        int targetMajorVersion,
        Func<string, Task<(IReadOnlyList<string> Versions, PackageTarget.SearchFailed? Error)>> publishedVersions,
        CancellationToken cancellationToken = default
    )
    {
        var rewriter = new ProjectFileRewriter(projectFile);
        var versions = rewriter.PackageReferenceVersions(PackageId);
        if (versions.Count == 0)
            return new MigrationResult();

        var majors = versions.Select(MajorOf).ToList();
        if (majors.Contains(null))
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "project.codelistsUnreadableVersion",
                        $"{PackageId} has a version the upgrade cannot read ({string.Join(", ", versions)}). "
                            + $"Set it to a {targetMajorVersion}.x version, or the app stops at startup.",
                        [_project]
                    ),
                ]
            );
        }
        if (majors.All(major => major >= targetMajorVersion))
            return new MigrationResult();

        var (published, error) = await publishedVersions(PackageId);
        if (error is not null)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Failed(
                        "project.codelistsSearchFailed",
                        $"dotnet package search failed for {error.PackageId} with exit code {error.ExitCode}: {error.Diagnostic}",
                        [_project]
                    ),
                ]
            );
        }

        var target = V9PackageVersionResolver.LatestOfMajor(published, targetMajorVersion);
        if (target is null)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "project.codelistsNoTarget",
                        $"{PackageId} {string.Join(", ", versions)} is built for an older Altinn.App and stops the app at "
                            + $"startup, but the NuGet sources have no {targetMajorVersion}.x version of it. Upgrade it when "
                            + "one is published, or remove it.",
                        [_project]
                    ),
                ]
            );
        }

        rewriter.SetPackageReferenceVersion(PackageId, target);
        return new MigrationResult(
            findings:
            [
                UpgradeFinding.Changed(
                    "project.codelistsUpgraded",
                    $"{PackageId} moved from {string.Join(", ", versions.Distinct())} to {target}",
                    [_project]
                ),
            ],
            edits: rewriter.PlanEdits(cancellationToken)
        );
    }

    /// <summary>The major version a reference asks for, the lowest it accepts when it is a range.</summary>
    private static int? MajorOf(string? version)
    {
        if (NuGetVersion.TryParse(version ?? "", out var exact))
            return exact.Major;
        return VersionRange.TryParse(version ?? "", out var range) && range.MinVersion is { } minimum
            ? minimum.Major
            : null;
    }
}
