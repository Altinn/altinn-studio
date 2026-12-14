using System.Diagnostics;
using System.Text.Json;
using Altinn.Studio.StudioctlServer.Platform;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class V9PackageVersionResolver
{
    /// <param name="includeFiksClient">
    /// Whether the version must also exist for Altinn.App.Clients.Fiks, which the app references and which moves to
    /// the same version.
    /// </param>
    public static async Task<string> ResolveLatestTargetVersion(
        string projectFolder,
        int targetMajorVersion,
        string minimumVersion,
        bool includeFiksClient,
        CancellationToken cancellationToken
    )
    {
        var apiVersions = await SearchPackageVersions("Altinn.App.Api", projectFolder, cancellationToken);
        var coreVersions = await SearchPackageVersions("Altinn.App.Core", projectFolder, cancellationToken);
        var fiksVersions = includeFiksClient
            ? await SearchPackageVersions("Altinn.App.Clients.Fiks", projectFolder, cancellationToken)
            : null;
        return ResolveLatestTargetVersion(apiVersions, coreVersions, targetMajorVersion, minimumVersion, fiksVersions);
    }

    internal static string ResolveLatestTargetVersion(
        IReadOnlyCollection<string> apiVersions,
        IReadOnlyCollection<string> coreVersions,
        int targetMajorVersion,
        string minimumVersion,
        IReadOnlyCollection<string>? fiksVersions = null
    )
    {
        var coreVersionSet = coreVersions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fiksVersionSet = fiksVersions?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var minimum = NuGetVersion.Parse(minimumVersion);
        var latest = apiVersions
            .Where(coreVersionSet.Contains)
            .Where(value => fiksVersionSet?.Contains(value) ?? true)
            .Select(value => NuGetVersion.TryParse(value, out var version) ? version : null)
            .OfType<NuGetVersion>()
            .Where(v => v.Major == targetMajorVersion && v >= minimum)
            .OrderBy(v => v.IsPrerelease)
            .ThenByDescending(v => v)
            .FirstOrDefault();

        if (latest is null)
        {
            var packages = fiksVersionSet is null
                ? "Altinn.App.Api/Altinn.App.Core"
                : "Altinn.App.Api/Altinn.App.Core/Altinn.App.Clients.Fiks";
            throw new InvalidOperationException(
                $"Could not find a common {packages} version with major version {targetMajorVersion} "
                    + $"at least {minimumVersion} in the configured NuGet package sources."
            );
        }

        return latest.OriginalVersion ?? latest.ToNormalizedString();
    }

    /// <summary>The newest of <paramref name="versions"/> with major version <paramref name="major"/>, stable before prerelease.</summary>
    internal static string? LatestOfMajor(IEnumerable<string> versions, int major)
    {
        var latest = versions
            .Select(value => NuGetVersion.TryParse(value, out var version) ? version : null)
            .OfType<NuGetVersion>()
            .Where(v => v.Major == major)
            .OrderBy(v => v.IsPrerelease)
            .ThenByDescending(v => v)
            .FirstOrDefault();
        return latest is null ? null : latest.OriginalVersion ?? latest.ToNormalizedString();
    }

    internal static async Task<IReadOnlyList<string>> SearchPackageVersions(
        string packageId,
        string projectFolder,
        CancellationToken cancellationToken
    )
    {
        var startInfo = ProcessUtil.CreateDotnetStartInfo(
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
        await process.WaitForExitAsync(cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"dotnet package search failed for {packageId} with exit code {process.ExitCode}: {stderr.Trim()}"
            );
        }

        return ParsePackageSearchResult(stdout, packageId);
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
