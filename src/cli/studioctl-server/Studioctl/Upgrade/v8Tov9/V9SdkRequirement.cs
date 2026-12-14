using System.ComponentModel;
using System.Diagnostics;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class V9SdkRequirement
{
    internal const string MinimumVersion = "11.0.100";

    public static Task<UpgradeFinding?> FindProblem(
        string projectFolder,
        string minimumVersion,
        CancellationToken cancellationToken
    ) => FindProblem(projectFolder, minimumVersion, RunDotnet, cancellationToken);

    internal static async Task<UpgradeFinding?> FindProblem(
        string projectFolder,
        string minimumVersion,
        Func<string, string, CancellationToken, Task<DotnetResult>> runDotnet,
        CancellationToken cancellationToken
    )
    {
        var minimum = NuGetVersion.Parse(minimumVersion);
        var required = $"Upgrading to v9 requires .NET SDK {minimumVersion} or newer.";
        var download = $"https://dotnet.microsoft.com/download/dotnet/{Version.Parse(minimumVersion).Major}.0";

        DotnetResult version;
        try
        {
            version = await runDotnet(projectFolder, "--version", cancellationToken);
        }
        catch (Win32Exception exception)
        {
            return UpgradeFinding.Failed(
                "sdk.start",
                $"dotnet could not be started for {projectFolder}: {exception.Message}. {required} SDK download: {download}."
            );
        }

        if (version.ExitCode != 0)
            return UpgradeFinding.Failed(
                "sdk.versionFailed",
                WithOutput(
                    $"dotnet --version failed for {projectFolder} (exit code {version.ExitCode}). {required}",
                    version
                )
            );

        if (!NuGetVersion.TryParse(version.StandardOutput.Trim(), out var selected))
            return UpgradeFinding.Failed(
                "sdk.invalidVersion",
                WithOutput(
                    $"Could not read the .NET SDK version dotnet selects for {projectFolder}. {required}",
                    version
                )
            );

        if (selected >= minimum)
            return null;

        var selectedText = $".NET SDK {selected} is selected for {projectFolder}. {required}";
        DotnetResult available;
        try
        {
            available = await runDotnet(projectFolder, "--list-sdks", cancellationToken);
        }
        catch (Win32Exception exception)
        {
            return UpgradeFinding.Failed(
                "sdk.listStart",
                $"{selectedText} dotnet --list-sdks could not be started: {exception.Message}."
            );
        }

        if (available.ExitCode != 0)
            return UpgradeFinding.Failed(
                "sdk.listFailed",
                WithOutput($"{selectedText} dotnet --list-sdks failed (exit code {available.ExitCode}).", available)
            );

        var eligible = ParseSdkList(available.StandardOutput).Where(v => v >= minimum).Max();
        var globalJson = FindGlobalJson(projectFolder);
        if (eligible is null)
        {
            var suffix = globalJson is null ? "" : $" SDK selection is configured by {globalJson}.";
            return UpgradeFinding.Failed(
                "sdk.notInstalled",
                $"{selectedText} No .NET SDK {minimumVersion} or newer is available to dotnet in {projectFolder}. SDK download: {download}.{suffix}"
            );
        }

        var availableText = $".NET SDK {eligible} is available to dotnet in {projectFolder}.";
        var prereleaseSuffix = eligible.IsPrerelease ? " and allowPrerelease to true." : ".";
        var hint = globalJson is null
            ? "dotnet does not select it."
            : $"Set sdk.version in {globalJson} to {eligible}{prereleaseSuffix}";
        return UpgradeFinding.Failed("sdk.notSelected", $"{selectedText} {availableText} {hint}");
    }

    private static string WithOutput(string message, DotnetResult result)
    {
        var blocks = new List<string> { message };
        if (!string.IsNullOrWhiteSpace(result.StandardError))
            blocks.Add($"dotnet stderr:{Environment.NewLine}{result.StandardError.Trim()}");
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            blocks.Add($"dotnet stdout:{Environment.NewLine}{result.StandardOutput.Trim()}");
        return string.Join(Environment.NewLine + Environment.NewLine, blocks);
    }

    private static IReadOnlyList<NuGetVersion> ParseSdkList(string output) =>
        output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', 2)[0])
            .Select(value => NuGetVersion.TryParse(value, out var version) ? version : null)
            .OfType<NuGetVersion>()
            .ToList();

    private static string? FindGlobalJson(string projectFolder)
    {
        for (var directory = new DirectoryInfo(projectFolder); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "global.json");
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static async Task<DotnetResult> RunDotnet(
        string projectFolder,
        string argument,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = DotnetProcess.StartInfo(argument);
        startInfo.WorkingDirectory = projectFolder;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await DotnetProcess.WaitForExitOrKillAsync(process, cancellationToken);
        return new DotnetResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    internal sealed record DotnetResult(int ExitCode, string StandardOutput, string StandardError);
}
