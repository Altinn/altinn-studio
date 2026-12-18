using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>What <c>dotnet</c> reports about the SDK selected in a folder.</summary>
internal abstract record DotnetSdk
{
    private DotnetSdk() { }

    /// <summary>The selected SDK is at least the minimum version asked for.</summary>
    public sealed record Compatible(NuGetVersion Version) : DotnetSdk;

    /// <summary>The selected SDK is older than the minimum version asked for.</summary>
    public sealed record Older(NuGetVersion Selected, ValueList<NuGetVersion> Installed, string? GlobalJson)
        : DotnetSdk;

    /// <summary><c>dotnet</c> could not be started for <c>--version</c> or <c>--list-sdks</c>.</summary>
    public sealed record StartFailed(string Error, NuGetVersion? Selected = null) : DotnetSdk;

    /// <summary><c>dotnet --version</c> or <c>dotnet --list-sdks</c> exited with a non-zero status.</summary>
    public sealed record CommandFailed(
        int ExitCode,
        string StandardOutput,
        string StandardError,
        NuGetVersion? Selected = null
    ) : DotnetSdk;

    /// <summary><c>dotnet --version</c> exited with zero without a readable SDK version.</summary>
    public sealed record InvalidVersion(string StandardOutput, string StandardError) : DotnetSdk;
}

/// <summary>What <c>dotnet build</c> gave: whether it built, and its errors when it did not.</summary>
internal sealed record BuildResult(int ExitCode, ValueList<BuildError> Errors);

/// <summary>An error of a build as MSBuild prints it, with the file of the app it is in when it is in one.</summary>
internal sealed record BuildError(string Text, AppPath? Path, int Line);

/// <summary>
/// The <c>dotnet</c> command: restores and builds in the private folder of an upgrade, and asks which SDK a folder
/// selects.
/// </summary>
internal static partial class Dotnet
{
    public static async Task<RestoreResult> Restore(
        AppFolder folder,
        AppPath project,
        IReadOnlyList<string> options,
        CancellationToken token
    )
    {
        try
        {
            return await RestoreProject(folder, project, options, token);
        }
        catch (Exception error)
            when (error
                    is IOException
                        or UnauthorizedAccessException
                        or Win32Exception
                        or InvalidOperationException
                        or JsonException
                        or KeyNotFoundException
                        or System.Xml.XmlException
            )
        {
            return new RestoreResult(new Dictionary<string, NuGetVersion>(), error.Message, null);
        }
    }

    private static async Task<RestoreResult> RestoreProject(
        AppFolder folder,
        AppPath project,
        IReadOnlyList<string> options,
        CancellationToken token
    )
    {
        // The folder is no Git repository, so a project that installs Git hooks with Husky when it is restored must
        // not try to.
        List<string> arguments = ["restore", folder.File(project), "-tl:off", "-p:HUSKY=0", .. options];
        var projectFolder =
            Path.GetDirectoryName(folder.File(project))
            ?? throw new InvalidOperationException($"{project} is in no folder.");

        // An app can say where NuGet keeps packages, even by a path outside the folder. Keep them with the build
        // output of the folder then, so that nothing is written outside it.
        if (SetsPackagesFolder(folder.Path) || SetsPackagesFolder(projectFolder))
            arguments.AddRange(["--packages", Path.Combine(projectFolder, "obj", "studioctl-packages")]);

        // A previous restore can leave a lock file the app never had. The tool folder already puts back
        // the original bytes of files the app did have.
        foreach (var path in LockFiles(folder))
        {
            var lockFile = folder.File(path);
            if (folder.AppFile(lockFile) is null)
                File.Delete(lockFile);
        }

        // An early SDK or MSBuild error can leave the assets of a different snapshot in place.
        var assets = Path.Combine(projectFolder, "obj", "project.assets.json");
        if (File.Exists(assets))
            File.Delete(assets);
        var (output, exitCode) = await Run(folder.Path, arguments, token);
        var result = File.Exists(assets)
            ? RestoreResult.Read(await File.ReadAllBytesAsync(assets, token))
            : new RestoreResult(new Dictionary<string, NuGetVersion>(), null, null);
        if (exitCode == 0)
            return result;

        // An MSBuild failure before NuGet ran has no structured diagnostic.
        var error =
            result.Error ?? output.Split('\n').Select(line => line.Trim()).LastOrDefault(line => Error().IsMatch(line));
        return result with { Error = $"dotnet restore exited with {exitCode}{(error is null ? "" : $": {error}")}" };
    }

    /// <summary>
    /// Builds a project that <see cref="Restore"/> has restored in the folder. The output has each error on one line,
    /// and once for each time MSBuild reports it.
    /// </summary>
    public static async Task<BuildResult> Build(AppFolder folder, AppPath project, CancellationToken token)
    {
        // With -tl:off the console logger prints each error on one line, and NoSummary leaves out the second list.
        var (output, exitCode) = await Run(
            folder.Path,
            [
                "build",
                folder.File(project),
                "--no-restore",
                "-tl:off",
                "-nologo",
                "-v:q",
                "-clp:NoSummary",
                "-p:HUSKY=0",
            ],
            token
        );
        return new BuildResult(exitCode, exitCode == 0 ? [] : BuildErrors(output, folder));
    }

    internal static ValueList<BuildError> BuildErrors(string output, AppFolder folder)
    {
        // MSBuild prints paths with links resolved, and the temporary folder on macOS is behind one.
        string[] roots =
        [
            folder.Path + Path.DirectorySeparatorChar,
            RealPath(folder.Path) + Path.DirectorySeparatorChar,
        ];
        return
        [
            .. output
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => Error().IsMatch(line))
                .Select(line => ProjectSuffix().Replace(line, ""))
                .Select(line =>
                    Array.Find(roots, root => line.StartsWith(root, StringComparison.OrdinalIgnoreCase)) is { } root
                        ? line[root.Length..]
                        : line
                )
                .Distinct(StringComparer.Ordinal)
                .Select(line =>
                    ErrorPlace().Match(line) is { Success: true } at
                    && folder.AppFile(folder.Path + Path.DirectorySeparatorChar + at.Groups["file"].Value) is { } path
                        ? new BuildError(line, path, int.Parse(at.Groups["line"].Value, CultureInfo.InvariantCulture))
                        : new BuildError(line, null, 0)
                ),
        ];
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

    private static IEnumerable<AppPath> LockFiles(AppFolder folder) =>
        folder
            .Files.Where(path => path.Value.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(path => path.Parent?.Combine("packages.lock.json") ?? AppPath.Parse("packages.lock.json"))
            .Distinct();

    internal static IEnumerable<FileWrite> UpdatedLockFiles(AppFolder folder, AppSnapshot app)
    {
        foreach (var path in LockFiles(folder))
        {
            if (app.Find(path) is not { } original || folder.Read(original.Path) is not { } bytes)
                continue;

            var before = original.Content.Bytes.Span;
            if (
                before.SequenceEqual(bytes)
                || TextContent.TryDecode(before, out var oldText)
                    && TextContent.TryDecode(bytes, out var newText)
                    && oldText.EqualsIgnoringBomAndLineEndings(newText)
            )
                continue;

            yield return new FileWrite(original.Path, original.Content, new AppFileContent(() => bytes));
        }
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

    /// <summary>
    /// The app's root folder and each named subfolder that exists beneath it, as full paths. <c>dotnet</c> can select
    /// a different SDK in a subfolder when a <c>global.json</c> sits between them.
    /// </summary>
    public static ValueList<string> ExistingFolders(string root, params ReadOnlySpan<AppPath> subfolders)
    {
        var fullRoot = Path.GetFullPath(root);
        List<string> folders = [fullRoot];
        foreach (var subfolder in subfolders)
        {
            var candidate = Path.GetFullPath(Path.Combine(fullRoot, subfolder.Value));
            if (Directory.Exists(candidate) && !folders.Contains(candidate, StringComparer.Ordinal))
                folders.Add(candidate);
        }
        return [.. folders];
    }

    /// <summary>
    /// Asks <c>dotnet</c> which SDK it selects in <paramref name="folder"/>, and lists installed SDKs and the
    /// governing <c>global.json</c> only when the selected one is older than <paramref name="minimum"/>.
    /// </summary>
    public static Task<DotnetSdk> ProbeSdk(string folder, NuGetVersion minimum, CancellationToken token) =>
        ProbeSdk(folder, minimum, (workingFolder, argument, ct) => RunCommand(workingFolder, [argument], ct), token);

    internal static async Task<DotnetSdk> ProbeSdk(
        string folder,
        NuGetVersion minimum,
        Func<string, string, CancellationToken, Task<CommandResult>> run,
        CancellationToken token
    )
    {
        CommandResult version;
        try
        {
            version = await run(folder, "--version", token);
        }
        catch (Win32Exception error)
        {
            return new DotnetSdk.StartFailed(error.Message);
        }

        if (version.ExitCode != 0)
            return new DotnetSdk.CommandFailed(version.ExitCode, version.StandardOutput, version.StandardError);

        if (!NuGetVersion.TryParse(version.StandardOutput.Trim(), out var selected))
            return new DotnetSdk.InvalidVersion(version.StandardOutput, version.StandardError);

        if (selected >= minimum)
            return new DotnetSdk.Compatible(selected);

        CommandResult available;
        try
        {
            available = await run(folder, "--list-sdks", token);
        }
        catch (Win32Exception error)
        {
            return new DotnetSdk.StartFailed(error.Message, selected);
        }

        if (available.ExitCode != 0)
            return new DotnetSdk.CommandFailed(
                available.ExitCode,
                available.StandardOutput,
                available.StandardError,
                selected
            );

        return new DotnetSdk.Older(selected, ParseSdkList(available.StandardOutput), FindGlobalJson(folder));
    }

    internal sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError);

    private static ValueList<NuGetVersion> ParseSdkList(string output) =>
        [
            .. output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(' ', 2)[0])
                .Select(value => NuGetVersion.TryParse(value, out var version) ? version : null)
                .OfType<NuGetVersion>(),
        ];

    private static string? FindGlobalJson(string folder)
    {
        for (var directory = new DirectoryInfo(folder); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "global.json");
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static async Task<(string Output, int ExitCode)> Run(
        string folder,
        IEnumerable<string> arguments,
        CancellationToken token
    )
    {
        var result = await RunCommand(folder, arguments, token);
        return ($"{result.StandardOutput}\n{result.StandardError}", result.ExitCode);
    }

    private static async Task<CommandResult> RunCommand(
        string folder,
        IEnumerable<string> arguments,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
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
        // A build node kept for reuse keeps the output of the command that started it open, and reading it never ends.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var errors = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            return new CommandResult(process.ExitCode, await output, await errors);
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

    // The project MSBuild appends to each error, as in "... [/path/App.csproj]".
    [GeneratedRegex(@"\s+\[[^\[\]]+\]$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProjectSuffix();

    [GeneratedRegex(
        @"^(?<file>[^:(]+)\((?<line>[0-9]{1,9})[^)]*\)\s*:",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex ErrorPlace();
}
