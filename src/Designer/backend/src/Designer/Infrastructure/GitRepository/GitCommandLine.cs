using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Runs the git command line in a local clone.
/// </summary>
internal sealed class GitCommandLine
{
    private const string Executable = "git";

    /// <summary>
    /// Runs git with the given arguments in <paramref name="repositoryPath"/> and waits for it to exit.
    /// </summary>
    /// <exception cref="GitCommandException">Git could not start, or exited with an error.</exception>
    /// <exception cref="TimeoutException">Git ran longer than <paramref name="timeout"/>, and was killed.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled, and git was killed.</exception>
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
        // Both streams are read at once, so that git never blocks on a full pipe.
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> standardError = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCancellation.Token);
        }
        catch (OperationCanceledException exception)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"{command} timed out after {timeout}.", exception);
        }

        await standardOutput;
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
