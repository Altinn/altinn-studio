using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2;

/// <summary>The <c>dotnet</c> command, run in the private folder of an upgrade.</summary>
internal static partial class Dotnet
{
    /// <summary>
    /// Restores the packages of a project. Gives <c>null</c> when that went well, and otherwise what went wrong, with
    /// the error the restore printed last.
    /// </summary>
    public static async Task<string?> Restore(AppFolder folder, AppPath project, CancellationToken token)
    {
        // The folder is no Git repository, so a project that installs Git hooks with Husky when it is restored must
        // not try to.
        List<string> arguments = ["restore", folder.File(project), "-tl:off", "-p:HUSKY=0"];
        var projectFolder =
            Path.GetDirectoryName(folder.File(project))
            ?? throw new InvalidOperationException($"{project} is in no folder.");

        // An app can say where NuGet keeps packages, even by a path outside the folder. Keep them with the build
        // output of the folder then, so that nothing is written outside it.
        if (SetsPackagesFolder(folder.Path) || SetsPackagesFolder(projectFolder))
            arguments.AddRange(["--packages", Path.Combine(projectFolder, "obj", "studioctl-packages")]);

        var (output, exitCode) = await Run(folder.Path, arguments, token);
        if (exitCode == 0)
            return null;

        var error = output.Split('\n').Select(line => line.Trim()).LastOrDefault(line => Error().IsMatch(line));
        return $"dotnet restore exited with {exitCode}{(error is null ? "" : $": {error}")}";
    }

    /// <summary>
    /// The package sources NuGet uses for a project: the ones the <c>NuGet.Config</c> files from the project's folder
    /// upward name, and the ones of the person and the machine. Each is an address or a folder.
    /// </summary>
    public static async Task<ValueList<string>> PackageSources(
        AppFolder folder,
        AppPath project,
        CancellationToken token
    )
    {
        var workingDirectory = Path.GetDirectoryName(folder.File(project)) ?? folder.Path;
        while (!Directory.Exists(workingDirectory) && workingDirectory.Length > folder.Path.Length)
            workingDirectory = Path.GetDirectoryName(workingDirectory) ?? folder.Path;
        if (!Directory.Exists(workingDirectory))
            workingDirectory = folder.Path;

        var (output, exitCode) = await Run(workingDirectory, ["nuget", "list", "source", "--format", "short"], token);
        if (exitCode != 0)
            throw new InvalidOperationException($"dotnet nuget list source exited with {exitCode}: {output.Trim()}");

        // A line is what holds for the source, E when it is in use, and then the source.
        return
        [
            .. output
                .Split('\n')
                .Select(line => line.Trim().Split(' ', 2))
                .Where(parts => parts.Length == 2 && parts[0].Contains('E', StringComparison.Ordinal))
                .Select(parts => parts[1].Trim()),
        ];
    }

    private static async Task<(string Output, int ExitCode)> Run(
        string folder,
        IEnumerable<string> arguments,
        CancellationToken token
    )
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        // This process loads MSBuild itself and points these at its own copy, which is not the one the command is to
        // find for itself.
        foreach (var inherited in new[] { "MSBUILD_EXE_PATH", "MSBuildSDKsPath", "MSBuildExtensionsPath" })
            start.Environment.Remove(inherited);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var errors = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            return ($"{await output}\n{await errors}", process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    // Waiting stops when the upgrade is cancelled. The command and what it started go on until they are killed.
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(TimeSpan.FromSeconds(5));
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // It ended by itself in the meantime.
        }
    }

    private static bool SetsPackagesFolder(string folder) =>
        Directory.Exists(folder)
        && Directory
            .EnumerateFiles(folder)
            .Where(file => Path.GetFileName(file).Equals("NuGet.Config", StringComparison.OrdinalIgnoreCase))
            .Any(file =>
                XDocument
                    .Load(file)
                    .Descendants("add")
                    .Any(setting =>
                        string.Equals(
                            setting.Attribute("key")?.Value,
                            "globalPackagesFolder",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
            );

    // How MSBuild prints an error: where it is, when it knows, then "error", a code when it has one, and the text.
    // The word is the same in every language. An error over several lines repeats this before each line, and the
    // lines that only add detail are indented after the colon.
    [GeneratedRegex(
        @"^(?:(?:[A-Za-z]:)?[^:]*:)?\s*error(?:\s+[^\s:]*[0-9])?\s*:(?!\s{2})",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex Error();
}
