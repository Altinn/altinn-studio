using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Runs the git command line in a local clone.
/// </summary>
internal sealed partial class GitCommandLine
{
    private const string Executable = "git";
    private const int Sigterm = 15;
    private static readonly TimeSpan s_terminateGracePeriod = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Runs git with the given arguments in <paramref name="repositoryPath"/> and waits for it to exit.
    /// </summary>
    /// <exception cref="GitCommandException">Git could not start, or exited with an error.</exception>
    /// <exception cref="TimeoutException">Git ran longer than <paramref name="timeout"/>, and was stopped.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled, and git was stopped.</exception>
    public async Task RunAsync(
        string repositoryPath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        string command = $"{Executable} {string.Join(' ', arguments)}";
        var startInfo = new ProcessStartInfo(Executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(repositoryPath);
        // Designer opens clones whichever user owns them, as with libgit2.
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("safe.directory=*");
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Only the repository's own config and the arguments apply, and git never waits for input.
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["LC_ALL"] = "C";

        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            throw new GitCommandException($"Failed to start {command}.", exitCode: null, standardError: "", exception);
        }

        process.StandardInput.Close();
        // The process doesn't dispose readers that were read directly.
        using StreamReader outputReader = process.StandardOutput;
        using StreamReader errorReader = process.StandardError;
        // Both streams are read at once, so that git never blocks on a full pipe.
        Task<string> standardOutput = outputReader.ReadToEndAsync(CancellationToken.None);
        Task<string> standardError = errorReader.ReadToEndAsync(CancellationToken.None);

        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(timeout);
        try
        {
            // A child of git that outlives it can keep the pipes open, so reading them counts toward the timeout too.
            await Task.WhenAll(process.WaitForExitAsync(CancellationToken.None), standardOutput, standardError)
                .WaitAsync(timeoutCancellation.Token);
        }
        catch (OperationCanceledException exception) when (timeoutCancellation.IsCancellationRequested)
        {
            await StopAsync(process);
            // The readers are disposed on the way out, which ends the reads with an exception no one awaits.
            _ = standardOutput.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _ = standardError.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"{command} timed out after {timeout}.", exception);
        }

        string error = await standardError;
        if (process.ExitCode != 0)
        {
            throw new GitCommandException(
                $"{command} exited with code {process.ExitCode}: {error.Trim()}",
                process.ExitCode,
                error
            );
        }
    }

    /// <summary>
    /// Asks git to stop, so that it removes its lock and temporary files, and kills it and its children if it hasn't
    /// stopped after a grace period. A kill can't be caught, so git leaves its lock files behind.
    /// </summary>
    private static async Task StopAsync(Process process)
    {
        if (TrySendTerminate(process.Id))
        {
            using var gracePeriod = new CancellationTokenSource(s_terminateGracePeriod);
            try
            {
                await process.WaitForExitAsync(gracePeriod.Token);
                return;
            }
            catch (OperationCanceledException) { }
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        // The process exited meanwhile, or one of its children could not be killed.
        catch (Exception exception) when (exception is InvalidOperationException or AggregateException) { }

        using var killPeriod = new CancellationTokenSource(s_terminateGracePeriod);
        try
        {
            await process.WaitForExitAsync(killPeriod.Token);
        }
        catch (OperationCanceledException) { }
    }

    private static bool TrySendTerminate(int processId)
    {
        if (OperatingSystem.IsLinux())
        {
            return KillOnLinux(processId, Sigterm) == 0;
        }

        return OperatingSystem.IsMacOS() && KillOnMacOS(processId, Sigterm) == 0;
    }

    // The chiseled image has libc.so.6 but not the libc.so that the name "libc" resolves to on Linux.
    [LibraryImport("libc.so.6", EntryPoint = "kill", SetLastError = true)]
    private static partial int KillOnLinux(int processId, int signal);

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int KillOnMacOS(int processId, int signal);
}

/// <summary>
/// Git could not start, or exited with an error.
/// </summary>
internal sealed class GitCommandException(string message, int? exitCode, string standardError, Exception? inner = null)
    : Exception(message, inner)
{
    public int? ExitCode { get; } = exitCode;
    public string StandardError { get; } = standardError;
}
