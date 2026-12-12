using System.Diagnostics;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Package discovery may complete successfully without producing a usable target.</summary>
internal abstract record PackageTarget
{
    private PackageTarget() { }

    internal sealed record Available(string Version) : PackageTarget;

    internal sealed record NoCompatibleVersion : PackageTarget;

    internal sealed record SearchFailed(string PackageId, int ExitCode, string Diagnostic) : PackageTarget;
}

internal static class V9PackageVersionResolver
{
    public static async Task<PackageTarget> ResolveLatestTargetVersion(
        string projectFolder,
        int targetMajorVersion,
        string minimumVersion,
        CancellationToken cancellationToken
    )
    {
        var api = await SearchPackageVersions(FormsAppLibrary.ApiPackageName, projectFolder, cancellationToken);
        if (api.Error is not null)
            return api.Error;
        var core = await SearchPackageVersions(FormsAppLibrary.CorePackageName, projectFolder, cancellationToken);
        if (core.Error is not null)
            return core.Error;
        return ResolveLatestTargetVersion(api.Versions, core.Versions, targetMajorVersion, minimumVersion);
    }

    internal static PackageTarget ResolveLatestTargetVersion(
        IReadOnlyCollection<string> apiVersions,
        IReadOnlyCollection<string> coreVersions,
        int targetMajorVersion,
        string minimumVersion
    )
    {
        var coreVersionSet = coreVersions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var minimum = NuGetVersion.Parse(minimumVersion);
        var latest = apiVersions
            .Where(coreVersionSet.Contains)
            .Select(value => NuGetVersion.TryParse(value, out var version) ? version : null)
            .OfType<NuGetVersion>()
            .Where(v => v.Major == targetMajorVersion && v >= minimum)
            .OrderBy(v => v.IsPrerelease)
            .ThenByDescending(v => v)
            .FirstOrDefault();

        if (latest is null)
            return new PackageTarget.NoCompatibleVersion();

        return new PackageTarget.Available(latest.OriginalVersion ?? latest.ToNormalizedString());
    }

    private static async Task<(
        IReadOnlyList<string> Versions,
        PackageTarget.SearchFailed? Error
    )> SearchPackageVersions(string packageId, string projectFolder, CancellationToken cancellationToken)
    {
        var startInfo = DotnetProcess.StartInfo(
            "package",
            "search",
            packageId,
            "--exact-match",
            "--prerelease",
            "--format",
            "json"
        );
        startInfo.WorkingDirectory = projectFolder;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process =
            Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet package search.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await DotnetProcess.WaitForExitOrKillAsync(process, cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
            return ([], new PackageTarget.SearchFailed(packageId, process.ExitCode, stderr.Trim()));

        return (ParsePackageSearchResult(stdout, packageId), null);
    }

    internal static IReadOnlyList<string> ParsePackageSearchResult(string json, string packageId)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("searchResult", out var searchResult))
        {
            throw new InvalidOperationException($"Could not parse dotnet package search output for {packageId}.");
        }

        var versions = new List<string>();
        foreach (var source in searchResult.EnumerateArray())
        {
            if (!source.TryGetProperty("packages", out var packages))
                continue;

            foreach (var package in packages.EnumerateArray())
            {
                if (
                    package.TryGetProperty("id", out var id)
                    && package.TryGetProperty("version", out var version)
                    && string.Equals(id.GetString(), packageId, StringComparison.OrdinalIgnoreCase)
                    && version.GetString() is { } versionValue
                )
                {
                    versions.Add(versionValue);
                }
            }
        }

        return versions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
