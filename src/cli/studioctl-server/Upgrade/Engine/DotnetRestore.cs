using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>The dependency graph requires a higher version than the one NuGet resolved.</summary>
internal sealed record PackageDowngrade(string PackageId, string RequiredVersion, string CurrentVersion);

internal sealed record RestoreFailure(int ExitCode, string? Diagnostic);

/// <summary>Runs <c>dotnet restore</c> for the upgrade, and finds the error in its output.</summary>
internal static class DotnetRestore
{
    // MSBuild's canonical diagnostic format: an optional origin (a path, with a drive letter on Windows),
    // then "error", an optional code, which ends in a digit, and the text. The keyword is never localized.
    // A multi-line error is printed one line at a time behind the same prefix, and its indented lines
    // only add detail, so they are never the line to quote.
    private static readonly Regex _errorPattern = new(
        @"^(?:(?:[A-Za-z]:)?[^:]*:)?\s*error(?:\s+[^\s:]*[0-9])?\s*:(?!\s{2})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    // NuGet supplies the current and required versions in its NU1605 diagnostic. Only this adapter
    // depends on its wording. Select a known UI language for the restore that consumes this text.
    private static readonly Regex _downgradePattern = new(
        @"Detected package downgrade:[ \t]+(?<id>[\w.-]+)[ \t]+from[ \t]+(?<from>\S+)[ \t]+to[ \t]+(?<to>\S+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    internal sealed record DependencyCheck(IReadOnlyList<PackageDowngrade> Downgrades, RestoreFailure? Failure);

    internal static async Task<DependencyCheck> CheckDependencies(
        string projectFolder,
        string projectFile,
        Action<string, byte[]?, byte[]> recordExternalWrite,
        CancellationToken cancellationToken
    )
    {
        var (output, exitCode) = await Run(
            projectFolder,
            projectFile,
            configuration: null,
            cancellationToken,
            recordExternalWrite,
            language: "en-US"
        );
        // NU1605 can itself make restore exit nonzero. Keep the actionable floors even on failure.
        return new DependencyCheck(
            ParseDowngrades(output),
            exitCode == 0 ? null : new RestoreFailure(exitCode, FindError(output))
        );
    }

    internal static IReadOnlyList<PackageDowngrade> ParseDowngrades(string output)
    {
        var downgrades = new List<PackageDowngrade>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in _downgradePattern.Matches(output))
        {
            var id = match.Groups["id"].Value;
            var required = match.Groups["from"].Value;
            var current = match.Groups["to"].Value.TrimEnd('.');
            if (
                NuGetVersion.TryParse(required, out _)
                && NuGetVersion.TryParse(current, out _)
                && seen.Add($"{id}@{required}")
            )
                downgrades.Add(new PackageDowngrade(id, required, current));
        }

        return downgrades;
    }

    /// <summary>
    /// Restores the project and returns stdout followed by stderr. <c>-tl:off</c> keeps the console
    /// logger, which prints each error on one line: MSBUILDTERMINALLOGGER or the app's
    /// <c>Directory.Build.rsp</c> can turn on the terminal logger, which colors errors and splits them.
    /// </summary>
    /// <param name="projectFolder">Working directory for <c>dotnet restore</c>.</param>
    /// <param name="configuration">The configuration to restore for, or null for the project's default.</param>
    /// <param name="recordExternalWrite">The dependency rule owns lock changes. Analysis restores discard them.</param>
    /// <param name="language">An optional locale for a diagnostic parser in this adapter.</param>
    public static async Task<(string Output, int ExitCode)> Run(
        string projectFolder,
        string projectFile,
        string? configuration,
        CancellationToken cancellationToken,
        Action<string, byte[]?, byte[]>? recordExternalWrite = null,
        string? language = null
    )
    {
        // The private tree has no Git repository. Opt out of installing Husky hooks during
        // restore, just as in the design-time build. Leave the host and the app project alone.
        var startInfo = DotnetProcess.StartInfo("restore", projectFile, "-tl:off", "-p:HUSKY=0");
        if (language is not null)
            startInfo.Environment["DOTNET_CLI_UI_LANGUAGE"] = language;
        // A repository may place its NuGet cache under the checkout, even by absolute path.
        // Keep it with the other disposable build output in that case.
        if (HasPackageCacheSetting(projectFolder) || HasPackageCacheSetting(Path.GetDirectoryName(projectFile)))
        {
            startInfo.ArgumentList.Add("--packages");
            var directory =
                Path.GetDirectoryName(Path.GetFullPath(projectFile, projectFolder))
                ?? throw new InvalidDataException("The project file must have a parent directory.");
            startInfo.ArgumentList.Add(Path.Combine(directory, "obj", "studioctl-packages"));
        }
        if (configuration is not null)
        {
            startInfo.ArgumentList.Add($"-p:Configuration={configuration}");
        }
        startInfo.WorkingDirectory = projectFolder;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        var lockFile = NuGetLockFile.Capture(projectFolder, projectFile);
        using var process =
            Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet restore.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await DotnetProcess.WaitForExitOrKillAsync(process, cancellationToken);
        lockFile.Collect(recordExternalWrite);
        return ($"{await stdoutTask}\n{await stderrTask}", process.ExitCode);
    }

    private static bool HasPackageCacheSetting(string? directory)
    {
        if (directory is null || !Directory.Exists(directory))
            return false;
        foreach (
            var config in Directory
                .EnumerateFiles(directory)
                .Where(file => Path.GetFileName(file).Equals("NuGet.Config", StringComparison.OrdinalIgnoreCase))
        )
        {
            if (
                XDocument
                    .Load(config)
                    .Descendants("add")
                    .Any(entry =>
                        string.Equals(
                            entry.Attribute("key")?.Value,
                            "globalPackagesFolder",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
            )
                return true;
        }
        return false;
    }

    /// <summary>
    /// The error line that explains a failed restore, or null when the output holds none. The last line
    /// rarely is: restore also prints progress, warnings and a "Failed to restore" summary, and the first
    /// run of an SDK prints its welcome banner and notices to stderr.
    /// </summary>
    public static string? FindError(string output) =>
        output.Split('\n').Select(line => line.Trim()).LastOrDefault(IsErrorLine);

    /// <summary>Whether the line is an MSBuild error, in its canonical format.</summary>
    public static bool IsErrorLine(string line) => _errorPattern.IsMatch(line);
}
