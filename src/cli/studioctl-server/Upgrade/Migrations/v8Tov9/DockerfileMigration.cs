using System.Text;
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

    internal static async Task<MigrationResult> Plan(MigrationContext context, string targetFramework)
    {
        if (await context.App.Read(AppPaths.Dockerfile, context.CancellationToken) is not { } file)
            return new MigrationResult(findings: [UpgradeFinding.Skip("project.noDockerfile", "No Dockerfile found")]);

        if (!file.TryAsText(out var doc))
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "project.dockerfileEncoding",
                        "Dockerfile is not valid UTF-8. Update the .NET base image tag by hand to match the app.",
                        [file.Evidence()]
                    ),
                ]
            );

        var imageTag = GetImageTag(targetFramework);
        var text = doc.Text;
        var proposed = new StringBuilder(text.Length);
        var changed = new List<UpgradeEvidence>();
        var current = new List<UpgradeEvidence>();
        var line = 0;
        var pos = 0;
        while (pos < text.Length)
        {
            line++;
            var nextLf = text.IndexOf('\n', pos);
            var contentEnd = nextLf < 0 ? text.Length : nextLf;
            var hasCr = contentEnd > pos && text[contentEnd - 1] == '\r';
            var original = text[pos..(hasCr ? contentEnd - 1 : contentEnd)];
            var lineEnding = string.Empty;
            if (nextLf >= 0)
                lineEnding = hasCr ? "\r\n" : "\n";
            var updated = ReplaceImageTag(original, imageTag);
            proposed.Append(updated).Append(lineEnding);
            if (updated != original)
                changed.Add(file.Evidence(line, "FROM"));
            else if (IsDotnetBaseImage(original))
                current.Add(file.Evidence(line, "FROM"));
            pos = nextLf < 0 ? text.Length : nextLf + 1;
        }

        if (changed.Count > 0 && doc.ReplaceVerbatim(proposed.ToString()) is { } edit)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Changed(
                        "project.imageTagUpdated",
                        $"Updated to .NET image tag '{imageTag}'",
                        [.. changed]
                    ),
                ],
                edits: [edit]
            );
        }

        var finding =
            current.Count > 0
                ? UpgradeFinding.Skip(
                    "project.imageTagCurrent",
                    $"Already targets .NET image tag '{imageTag}'",
                    [.. current]
                )
                : UpgradeFinding.Manual(
                    "project.noDotnetImage",
                    "No .NET base image found in the Dockerfile. Update the .NET version by hand to match the app.",
                    [file.Evidence()]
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
