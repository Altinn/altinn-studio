using System.ComponentModel;
using System.Diagnostics;

namespace Altinn.Studio.Cli.Upgrade;

internal readonly record struct DotnetProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal static class DotnetProcess
{
    public static async Task<DotnetProcessResult> RunAsync(
        string workingDirectory,
        CancellationToken cancellationToken,
        params string[] arguments
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = StartInfo(arguments);
        startInfo.WorkingDirectory = workingDirectory;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await WaitForExitOrKillAsync(process, cancellationToken);
        return new DotnetProcessResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>
    /// Lets the dotnet host select the SDK for the child process and its working directory.
    /// MSBuildLocator sets these paths for in-process MSBuild; inheriting them would force child
    /// restores and builds to use that SDK, even when the app's global.json selects another one.
    /// </summary>
    public static ProcessStartInfo StartInfo(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        startInfo.Environment.Remove("MSBUILD_EXE_PATH");
        startInfo.Environment.Remove("MSBuildSDKsPath");
        startInfo.Environment.Remove("MSBuildExtensionsPath");
        return startInfo;
    }

    public static async Task WaitForExitOrKillAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // WaitForExitAsync only stops waiting on cancellation; the command (and its child
            // processes) keeps running unless killed explicitly.
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        await process.WaitForExitAsync(exitTimeout.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        // Bounded wait so cancellation cannot hang if a descendant ignores termination.
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Best-effort: the process may have exited between the check and the kill.
            }

            throw;
        }
    }

    public static string? FindGlobalJson(string directory)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var path = Path.Combine(current.FullName, "global.json");
            if (File.Exists(path))
                return path;
        }
        return null;
    }
}
