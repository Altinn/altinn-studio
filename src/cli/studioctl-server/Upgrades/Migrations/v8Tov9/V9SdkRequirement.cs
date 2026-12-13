using System.ComponentModel;
using System.Diagnostics;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Facts from SDK resolution in the checkout or app directory. Tool transcripts stay local.</summary>
internal sealed record SdkSelection(
    string Directory,
    string MinimumVersion,
    string? Selected = null,
    string? Eligible = null,
    bool AllowPrerelease = false,
    string? GlobalJson = null,
    V9SdkRequirement.DotnetResult? Probe = null,
    string? StartError = null
) : UpgradeDetail;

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
        var selection = new SdkSelection(projectFolder, minimumVersion);

        DotnetResult version;
        try
        {
            version = await runDotnet(projectFolder, "--version", cancellationToken);
        }
        catch (Win32Exception exception)
        {
            return UpgradeFinding.Failed("sdk.start", selection with { StartError = exception.Message });
        }

        if (version.ExitCode != 0)
            return UpgradeFinding.Failed("sdk.versionFailed", selection with { Probe = version });

        if (!NuGetVersion.TryParse(version.StandardOutput.Trim(), out var selected))
            return UpgradeFinding.Failed("sdk.invalidVersion", selection with { Probe = version });

        if (selected >= minimum)
            return null;

        selection = selection with { Selected = selected.ToString() };
        DotnetResult available;
        try
        {
            available = await runDotnet(projectFolder, "--list-sdks", cancellationToken);
        }
        catch (Win32Exception exception)
        {
            return UpgradeFinding.Failed("sdk.listStart", selection with { StartError = exception.Message });
        }

        if (available.ExitCode != 0)
            return UpgradeFinding.Failed("sdk.listFailed", selection with { Probe = available });

        var eligible = ParseSdkList(available.StandardOutput).Where(version => version >= minimum).Max();
        selection = selection with
        {
            GlobalJson = FindGlobalJson(projectFolder),
            Eligible = eligible?.ToString(),
            AllowPrerelease = eligible?.IsPrerelease == true,
        };
        return UpgradeFinding.Failed(eligible is null ? "sdk.notInstalled" : "sdk.notSelected", selection);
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
