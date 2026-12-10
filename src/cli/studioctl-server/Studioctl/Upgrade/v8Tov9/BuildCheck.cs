using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Altinn.Studio.StudioctlServer.Platform;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Builds the upgraded app, so the report can say when it does not build. The steps before report what they could
/// not do, but only the compiler and the app's analyzers, such as the process checks, know whether what is left
/// builds.
/// </summary>
internal static class BuildCheck
{
    /// <summary>The most errors the report lists one by one.</summary>
    internal const int MaxListedErrors = 25;

    // The project MSBuild appends to each diagnostic, as in "... [/path/App.csproj]".
    private static readonly Regex _projectSuffix = new(
        @"\s+\[[^\[\]]+\]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    /// <summary>
    /// Runs <c>dotnet build</c> on the project and returns stdout followed by stderr. <c>-tl:off</c> keeps the
    /// console logger, which prints each error on one line, and <c>-clp:NoSummary</c> prints each error once.
    /// </summary>
    public static async Task<(string Output, int ExitCode)> RunAsync(
        string projectFolder,
        string projectFile,
        CancellationToken cancellationToken
    )
    {
        var startInfo = ProcessUtil.CreateDotnetStartInfo(
            "build",
            projectFile,
            "-tl:off",
            "-nologo",
            "-v:q",
            "-clp:NoSummary"
        );
        startInfo.WorkingDirectory = projectFolder;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process =
            Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet build.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Best-effort: the process may have exited between the check and the kill.
            }

            throw;
        }

        return ($"{await stdoutTask}\n{await stderrTask}", process.ExitCode);
    }

    /// <summary>
    /// The distinct errors in the build output, in the order MSBuild printed them, with paths under
    /// <paramref name="projectFolder"/> made relative to it and the project suffix removed.
    /// </summary>
    public static IReadOnlyList<string> FindErrors(string output, string projectFolder)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder)) + Path.DirectorySeparatorChar;
        return output
            .Split('\n')
            .Select(static line => line.Trim())
            .Where(DotnetRestore.IsErrorLine)
            .Select(line => _projectSuffix.Replace(line, ""))
            .Select(line => line.StartsWith(folder, StringComparison.Ordinal) ? line[folder.Length..] : line)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
