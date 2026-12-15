using System.Diagnostics;
using System.Text.Json;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGetVersion = NuGet.Versioning.NuGetVersion;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Package discovery may complete successfully without producing a usable target.</summary>
internal abstract record PackageTarget
{
    private PackageTarget() { }

    internal sealed record Available(SemanticVersion Version) : PackageTarget;

    internal sealed record NoCompatibleVersion(bool IncludesFiksClient = false) : PackageTarget;

    internal sealed record SearchFailed(string PackageId, int ExitCode, string Diagnostic) : PackageTarget;
}

internal static class V9PackageVersionResolver
{
    internal const string FiksClientPackageName = "Altinn.App.Clients.Fiks";

    /// <param name="includeFiksClient">
    /// Whether the version must also exist for Altinn.App.Clients.Fiks, which the app references and which moves to
    /// the same version.
    /// </param>
    public static async Task<PackageTarget> Resolve(
        string projectFolder,
        int targetMajorVersion,
        string minimumVersion,
        bool includeFiksClient,
        CancellationToken cancellationToken
    )
    {
        var apiTask = SearchPackageVersions(FormsAppLibrary.ApiPackageName, projectFolder, cancellationToken);
        var coreTask = SearchPackageVersions(FormsAppLibrary.CorePackageName, projectFolder, cancellationToken);
        var fiksTask = includeFiksClient
            ? SearchPackageVersions(FiksClientPackageName, projectFolder, cancellationToken)
            : null;
        await Task.WhenAll(new Task?[] { apiTask, coreTask, fiksTask }.OfType<Task>());
        var api = await apiTask;
        if (api.Error is not null)
            return api.Error;
        var core = await coreTask;
        if (core.Error is not null)
            return core.Error;
        IReadOnlyList<string>? fiksVersions = null;
        if (fiksTask is not null)
        {
            var fiks = await fiksTask;
            if (fiks.Error is not null)
                return fiks.Error;
            fiksVersions = fiks.Versions;
        }
        return Resolve(api.Versions, core.Versions, targetMajorVersion, minimumVersion, fiksVersions);
    }

    internal static PackageTarget Resolve(
        IReadOnlyCollection<string> apiVersions,
        IReadOnlyCollection<string> coreVersions,
        int targetMajorVersion,
        string minimumVersion,
        IReadOnlyCollection<string>? fiksVersions = null
    )
    {
        var coreVersionSet = coreVersions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fiksVersionSet = fiksVersions?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var minimum = SemanticVersion.Parse(minimumVersion);
        var latest = apiVersions
            .Where(coreVersionSet.Contains)
            .Where(value => fiksVersionSet?.Contains(value) ?? true)
            .Select(value => SemanticVersion.TryParse(value, out var version) ? version : null)
            .OfType<SemanticVersion>()
            .Where(v => v.Major == targetMajorVersion && v >= minimum)
            .OrderBy(v => v.IsPreRelease)
            .ThenByDescending(v => v)
            .FirstOrDefault();

        if (latest is null)
            return new PackageTarget.NoCompatibleVersion(IncludesFiksClient: fiksVersionSet is not null);

        return new PackageTarget.Available(latest);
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
        return latest?.OriginalVersion ?? latest?.ToNormalizedString();
    }

    internal static async Task<(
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
