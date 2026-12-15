using System.Diagnostics;
using System.Text.RegularExpressions;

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
    /// Restores and builds the project, and returns stdout followed by stderr of the step that failed, or of the
    /// build. The restore is the upgrade's own, which keeps a package cache under the app and the app's lock file out
    /// of the result, so the build does not restore again. <c>-tl:off</c> keeps the console logger, which prints each
    /// error on one line, and <c>-clp:NoSummary</c> prints each error once.
    /// </summary>
    public static async Task<(string Output, int ExitCode)> RunAsync(
        string projectFolder,
        string projectFile,
        CancellationToken cancellationToken
    )
    {
        var restore = await DotnetRestore.Run(projectFolder, projectFile, configuration: null, cancellationToken);
        if (restore.ExitCode != 0)
            return restore;

        var startInfo = DotnetProcess.StartInfo(
            "build",
            projectFile,
            "--no-restore",
            "-tl:off",
            "-nologo",
            "-v:q",
            "-clp:NoSummary",
            "-p:HUSKY=0"
        );
        startInfo.WorkingDirectory = projectFolder;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process =
            Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet build.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await DotnetProcess.WaitForExitOrKillAsync(process, cancellationToken);
        return ($"{await stdoutTask}\n{await stderrTask}", process.ExitCode);
    }

    /// <summary>
    /// The distinct errors in the build output, in the order MSBuild printed them, with paths under
    /// <paramref name="projectFolder"/> made relative to it and the project suffix removed.
    /// </summary>
    public static IReadOnlyList<string> FindErrors(string output, string projectFolder)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder));
        // MSBuild prints paths with links resolved, and the temporary folder on macOS is behind one.
        string[] folders = [folder + Path.DirectorySeparatorChar, RealPath(folder) + Path.DirectorySeparatorChar];
        return output
            .Split('\n')
            .Select(static line => line.Trim())
            .Where(DotnetRestore.IsErrorLine)
            .Select(line => _projectSuffix.Replace(line, ""))
            .Select(line =>
                Array.Find(folders, f => line.StartsWith(f, StringComparison.Ordinal)) is { } f
                    ? line[f.Length..]
                    : line
            )
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string RealPath(string path)
    {
        if (Path.GetDirectoryName(path) is not { } parent)
            return path;
        var full = Path.Combine(RealPath(parent), Path.GetFileName(path));
        return Directory.Exists(full) && Directory.ResolveLinkTarget(full, returnFinalTarget: true) is { } target
            ? RealPath(target.FullName)
            : full;
    }
}
