using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Updates the .NET base image tags in the app Dockerfile to match the target framework
/// of the upgraded project.
/// </summary>
internal static class DockerfileMigration
{
    // Matches "FROM mcr.microsoft.com/dotnet/{sdk|aspnet}:<tag>[ AS <stage>]"
    private static readonly Regex _sdkImagePattern = new(
        @"(^FROM mcr\.microsoft\.com/dotnet/sdk):(.+?)( AS .*)?$",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    private static readonly Regex _aspNetImagePattern = new(
        @"(^FROM mcr\.microsoft\.com/dotnet/aspnet):(.+?)( AS .*)?$",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    internal static async Task<MigrationResult> Migrate(
        string projectFolder,
        string targetFramework,
        CandidateWriter edits
    )
    {
        var dockerfilePath = Path.Combine(projectFolder, AppPaths.Dockerfile);
        if (!File.Exists(dockerfilePath))
            return new MigrationResult(
                findings: [UpgradeFinding.Skip("project.noDockerfile", subject: AppPaths.Dockerfile)]
            );

        var image = new DockerImageTarget(GetImageTag(targetFramework));
        var lines = await File.ReadAllLinesAsync(dockerfilePath);
        var changed = new List<UpgradeEvidence>();
        var current = new List<UpgradeEvidence>();
        for (var i = 0; i < lines.Length; i++)
        {
            var original = lines[i];
            var updated = ReplaceImageTag(original, image.Tag);
            if (updated != original)
            {
                lines[i] = updated;
                changed.Add(ProjectEvidence.File(AppPaths.Dockerfile, i + 1, "FROM"));
            }
            else if (IsDotnetBaseImage(original))
                current.Add(ProjectEvidence.File(AppPaths.Dockerfile, i + 1, "FROM"));
        }

        if (changed.Count > 0)
        {
            edits.WriteLines(dockerfilePath, lines);
            return new MigrationResult(
                findings: [UpgradeFinding.Changed("project.imageTagUpdated", image, AppPaths.Dockerfile, [.. changed])]
            );
        }

        var finding =
            current.Count > 0
                ? UpgradeFinding.Skip("project.imageTagCurrent", image, AppPaths.Dockerfile, [.. current])
                : UpgradeFinding.Manual(
                    "project.noDotnetImage",
                    image,
                    AppPaths.Dockerfile,
                    [ProjectEvidence.File(AppPaths.Dockerfile)]
                );
        return new MigrationResult(findings: [finding]);
    }

    /// <summary>
    /// Derives the .NET image tag from the target framework, e.g. "net10.0" => "10.0-alpine".
    /// </summary>
    private static string GetImageTag(string targetFramework)
    {
        var version = targetFramework.StartsWith("net", StringComparison.OrdinalIgnoreCase)
            ? targetFramework["net".Length..]
            : targetFramework;
        return $"{version}-alpine";
    }

    private static bool IsDotnetBaseImage(string line) =>
        _sdkImagePattern.IsMatch(line) || _aspNetImagePattern.IsMatch(line);

    private static string ReplaceImageTag(string line, string imageTag)
    {
        line = _sdkImagePattern.Replace(line, $"$1:{imageTag}$3");
        line = _aspNetImagePattern.Replace(line, $"$1:{imageTag}$3");
        return line;
    }
}
