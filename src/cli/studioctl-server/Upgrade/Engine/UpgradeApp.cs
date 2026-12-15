using System.Diagnostics;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Platform;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Exact on-disk file and folder names inside one directory, preserving their real casing.</summary>
internal sealed record DirectoryListing(IReadOnlySet<string> Files, IReadOnlySet<string> Directories)
{
    internal static DirectoryListing Empty { get; } =
        new(new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>An MSBuild import file read from an app or enclosing repository directory.</summary>
internal sealed record InheritedBuildFile(string DisplayPath, byte[] Bytes);

/// <summary>
/// Live handle to the app during one upgrade run: combines the pure read-side domain description,
/// canonical <see cref="AppPath"/> workspace access, and lazy Roslyn/MSBuild hydration for source and target phases.
/// </summary>
internal sealed class UpgradeApp
{
    private static readonly AppPath _defaultProjectPath = AppPath.Parse(AppPaths.Project);
    private AppDescription? _description;

    private UpgradeApp(
        string root,
        CheckoutPaths paths,
        AppDescription? description,
        bool caseInsensitive,
        AppPath? projectPath = null
    )
    {
        Root = Path.GetFullPath(root);
        Paths = paths;
        IsCaseInsensitive = caseInsensitive;
        IsProjectSubroot =
            new DirectoryInfo(Root).Name == AppPaths.App && !Directory.Exists(Path.Combine(Root, AppPaths.App));
        ProjectPath = projectPath ?? (IsProjectSubroot ? AppPath.Parse("App.csproj") : _defaultProjectPath);
        ProjectFile = UpgradeWorkspace.ResolvePath(Root, ProjectPath);
        UiPath = IsProjectSubroot ? AppPath.Parse(AppPaths.ProjectRelative(AppPaths.Ui)) : AppPath.Parse(AppPaths.Ui);
        _description = description;
    }

    internal static UpgradeApp From(UpgradeWorkspace workspace) =>
        new(workspace.Root, workspace.Paths, workspace.Source.Description, workspace.CaseInsensitive);

    internal static UpgradeApp Open(string root, bool? caseInsensitive = null, AppPath? projectPath = null)
    {
        var fullRoot = Path.GetFullPath(root);
        return new(
            fullRoot,
            new CheckoutPaths(fullRoot, fullRoot),
            description: null,
            caseInsensitive ?? UpgradeWorkspace.IsCaseInsensitive(fullRoot),
            projectPath
        );
    }

    internal string Root { get; }
    internal AppPath ProjectPath { get; }
    internal AppPath? ProjectDirectory => ProjectPath.Parent;
    internal string ProjectFile { get; }
    internal string SourceProjectFile => UpgradeWorkspace.ResolvePath(Paths.Source, ProjectPath);
    internal AppPath UiPath { get; }
    internal bool IsProjectSubroot { get; }
    internal bool IsCaseInsensitive { get; }
    internal StringComparer PathComparer =>
        IsCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal StringComparison PathComparison =>
        IsCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    internal CheckoutPaths Paths { get; }
    internal AppDescription Description => _description ??= UpgradeWorkspace.ReadDescription(Root);
    internal Compilation? SourceCompilation { get; private set; }

    /// <summary>Returns the workspace path for an app-content relative path (under <c>App/</c> unless opened on <c>App/</c>).</summary>
    internal AppPath InApp(string appRelativePath) =>
        IsProjectSubroot ? AppPath.Parse(appRelativePath) : AppPath.Parse(AppPaths.App).Combine(appRelativePath);

    /// <summary>Converts a workspace path into repository-rooted evidence path (always under <c>App/</c> when opened on <c>App/</c>).</summary>
    internal AppPath EvidencePath(AppPath workspacePath) =>
        IsProjectSubroot ? AppPath.Parse(AppPaths.App).Combine(workspacePath.Value) : workspacePath;

    /// <summary>Formats a workspace path for user-facing diagnostics; <see cref="CheckoutPaths.Local"/> rewrites the root.</summary>
    internal string DisplayPath(AppPath path) => Path.Join(Root, path.Value.Replace('/', Path.DirectorySeparatorChar));

    internal string ResolveOsPath(AppPath path) => UpgradeWorkspace.ResolvePath(Root, path);

    internal AppPath? TryToAppPath(string osPath) => UpgradeWorkspace.TryToAppPath(Root, osPath, IsCaseInsensitive);

    internal AppPath? TryResolveRelativeOsPath(string baseOsDirectory, string msbuildRelativePath)
    {
        if (string.IsNullOrWhiteSpace(msbuildRelativePath))
            return null;
        try
        {
            var normalized = msbuildRelativePath.Replace('\\', Path.DirectorySeparatorChar);
            return TryToAppPath(Path.GetFullPath(normalized, baseOsDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal IReadOnlyList<string> SdkProbeDirectories()
    {
        var projectDir = Path.GetDirectoryName(ProjectFile);
        return projectDir is null || string.Equals(projectDir, Root, PathComparison) ? [Root] : [Root, projectDir];
    }

    internal bool Exists(AppPath path) =>
        UpgradeWorkspace.ResolveExistingFile(Root, path, IsCaseInsensitive) is not null;

    internal bool Exists(string relativePath) => Exists(AppPath.Parse(relativePath));

    internal bool DirectoryExists(AppPath? directory = null) =>
        UpgradeWorkspace.ResolveExistingDirectory(Root, directory) is not null;

    internal DirectoryListing ListDirectory(AppPath? directory = null)
    {
        if (UpgradeWorkspace.ResolveExistingDirectory(Root, directory) is not { } fullDir)
            return DirectoryListing.Empty;

        var files = new HashSet<string>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in new DirectoryInfo(fullDir).EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            if (entry is FileInfo)
                files.Add(entry.Name);
            else if (entry is DirectoryInfo)
                directories.Add(entry.Name);
        }
        return new DirectoryListing(files, directories);
    }

    internal IReadOnlyList<AppPath> EnumerateDirectories(AppPath? directory = null)
    {
        if (UpgradeWorkspace.ResolveExistingDirectory(Root, directory) is not { } fullDir)
            return [];

        var results = new List<AppPath>();
        foreach (var entry in new DirectoryInfo(fullDir).EnumerateDirectories())
        {
            if (
                entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)
            )
                continue;
            if (AppPath.TryCombine(directory, entry.Name, out var child))
                results.Add(child);
        }
        results.Sort();
        return results;
    }

    internal IReadOnlyList<AppPath> EnumerateFiles(
        AppPath? directory = null,
        string searchPattern = "*",
        bool recursive = false,
        int? maxDepth = null,
        bool skipBuildOutput = true,
        bool skipDotDirectories = false
    )
    {
        if (UpgradeWorkspace.ResolveExistingDirectory(Root, directory) is not { } startDir)
            return [];

        var results = new List<AppPath>();
        Walk(new DirectoryInfo(startDir), directory, depth: 0);
        results.Sort();
        return results;

        void Walk(DirectoryInfo current, AppPath? currentRelative, int depth)
        {
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = current.EnumerateFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var entry in entries)
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;

                if (entry is DirectoryInfo childDir)
                {
                    if (!recursive || (maxDepth is { } limit && depth >= limit))
                        continue;
                    if (
                        childDir.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)
                        || childDir.Name.Equals(".vs", StringComparison.OrdinalIgnoreCase)
                        || (skipDotDirectories && childDir.Name.StartsWith('.'))
                        || (
                            skipBuildOutput
                            && (
                                childDir.Name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                                || childDir.Name.Equals("obj", StringComparison.OrdinalIgnoreCase)
                            )
                        )
                    )
                        continue;
                    if (AppPath.TryCombine(currentRelative, childDir.Name, out var childRel))
                        Walk(childDir, childRel, depth + 1);
                }
                else if (
                    entry is FileInfo
                    && MatchesPattern(entry.Name, searchPattern)
                    && AppPath.TryCombine(currentRelative, entry.Name, out var fileRel)
                )
                {
                    results.Add(fileRel);
                }
            }
        }
    }

    internal async Task<AppFile?> Read(AppPath path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return UpgradeWorkspace.ResolveExistingFile(Root, path, IsCaseInsensitive) is { } found
            ? new AppFile(found.ObservedPath, await File.ReadAllBytesAsync(found.FullPath, token))
            : null;
    }

    internal Task<AppFile?> Read(string relativePath, CancellationToken token) =>
        Read(AppPath.Parse(relativePath), token);

    internal AppFile? Read(AppPath path) =>
        UpgradeWorkspace.ResolveExistingFile(Root, path, IsCaseInsensitive) is { } found
            ? new AppFile(found.ObservedPath, File.ReadAllBytes(found.FullPath))
            : null;

    internal AppFile? Read(string relativePath) => Read(AppPath.Parse(relativePath));

    internal WorkspaceEdit.WriteFile Create(AppPath path, byte[] content) => WorkspaceEdit.Create(path, content);

    internal WorkspaceEdit.WriteFile Create(string relativePath, byte[] content) =>
        Create(AppPath.Parse(relativePath), content);

    internal WorkspaceEdit.WriteFile Create(AppPath path, string content) => Create(path, AppFileText.Encode(content));

    internal WorkspaceEdit.WriteFile Create(string relativePath, string content) =>
        Create(AppPath.Parse(relativePath), content);

    internal WorkspaceEdit.DeleteEmptyDirectory DeleteDirectory(AppPath directory, bool recursive = false) =>
        WorkspaceEdit.DeleteDirectory(directory, recursive);

    /// <summary>Pairs workspace <see cref="AppPath"/>s with compiler inputs carrying OS paths without merging distinct files.</summary>
    internal IReadOnlyDictionary<AppPath, T> MatchExternalPaths<T>(
        IEnumerable<AppPath> sourcePaths,
        IEnumerable<T> candidates,
        Func<T, string?> candidateOsPath
    )
    {
        var sources = sourcePaths
            .Select(path => (Original: path, Full: UpgradeWorkspace.ResolvePath(Root, path)))
            .ToArray();
        var targets = new List<(T Item, string Full)>();
        foreach (var candidate in candidates)
        {
            if (candidateOsPath(candidate) is { Length: > 0 } osPath)
                targets.Add((candidate, Path.GetFullPath(osPath)));
        }

        var exactTargets = targets.ToLookup(target => target.Full, StringComparer.Ordinal);
        var foldedSources = sources.ToLookup(source => source.Full, StringComparer.OrdinalIgnoreCase);
        var foldedTargets = targets.ToLookup(target => target.Full, StringComparer.OrdinalIgnoreCase);
        var matches = new Dictionary<AppPath, T>();
        foreach (var sourceGroup in sources.GroupBy(source => source.Full, StringComparer.Ordinal))
        {
            if (sourceGroup.Count() != 1)
                continue;
            var source = sourceGroup.Single();
            var exact = exactTargets[source.Full].ToArray();
            if (exact.Length == 1)
            {
                matches.Add(source.Original, exact[0].Item);
            }
            else if (
                exact.Length == 0
                && IsCaseInsensitive
                && foldedSources[source.Full].Count() == 1
                && foldedTargets[source.Full].Count() == 1
            )
            {
                var target = foldedTargets[source.Full].Single();
                if (SameExistingFile(source.Full, target.Full))
                    matches.Add(source.Original, target.Item);
            }
        }
        return matches;
    }

    /// <summary>
    /// Reads the nearest MSBuild directory import file(s) starting from <see cref="ProjectDirectory"/> up to the
    /// repository root (or optionally up to the filesystem root when <paramref name="stopAtRoot"/> is <c>false</c>).
    /// </summary>
    internal IReadOnlyList<InheritedBuildFile> ReadNearestBuildFiles(
        IReadOnlyList<string> fileNames,
        bool stopAtRoot = true,
        bool searchSourceCheckout = false
    )
    {
        var baseRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(searchSourceCheckout ? Paths.Source : Root));
        var startDir = Path.GetDirectoryName(UpgradeWorkspace.ResolvePath(baseRoot, ProjectPath));
        var found = new List<InheritedBuildFile>();
        foreach (var fileName in fileNames)
        {
            for (var directory = startDir; directory is not null; directory = Path.GetDirectoryName(directory))
            {
                var candidate = Path.Combine(directory, fileName);
                if (File.Exists(candidate))
                {
                    found.Add(new InheritedBuildFile(candidate, File.ReadAllBytes(candidate)));
                    break;
                }

                if (
                    stopAtRoot
                    && string.Equals(
                        Path.TrimEndingDirectorySeparator(directory),
                        baseRoot,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    break;
            }
        }
        return found;
    }

    /// <summary>
    /// Reads a <c>Directory.Build.props</c> from parent directories strictly above <see cref="CheckoutPaths.Source"/>
    /// up to <paramref name="studioRoot"/> or the enclosing <c>.git</c> boundary, when the app has no local one.
    /// </summary>
    internal byte[]? ReadParentBuildProps(string? studioRoot = null)
    {
        if (
            File.Exists(Path.Combine(Paths.Source, AppPaths.App, AppPaths.BuildPropsName))
            || File.Exists(Path.Combine(Paths.Source, AppPaths.BuildPropsName))
        )
            return null;

        var normalizedSource = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Paths.Source));
        var stopAt = ResolveParentBoundary(normalizedSource, studioRoot);
        if (stopAt is null)
            return null;

        for (
            var dir = Path.GetDirectoryName(normalizedSource);
            dir is not null && IsWithinBoundary(dir, stopAt, PathComparison);
            dir = Path.GetDirectoryName(dir)
        )
        {
            var candidate = Path.Combine(dir, AppPaths.BuildPropsName);
            if (File.Exists(candidate))
            {
                try
                {
                    return File.ReadAllBytes(candidate);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }
            if (string.Equals(Path.TrimEndingDirectorySeparator(dir), stopAt, PathComparison))
                break;
        }
        return null;
    }

    /// <summary>
    /// Reads <c>obj/project.assets.json</c> for this app's project and verifies it belongs to <see cref="ProjectFile"/>.
    /// </summary>
    internal JsonDocument? ReadRestoredProjectAssets()
    {
        var project = Path.GetFullPath(ProjectFile);
        var path = Path.Join(Path.GetDirectoryName(project), "obj", "project.assets.json");
        try
        {
            using var stream = File.OpenRead(path);
            var assets = JsonDocument.Parse(stream);
            var document = assets.RootElement;
            if (
                document.ValueKind == JsonValueKind.Object
                && document.TryGetProperty("project", out var proj)
                && proj.ValueKind == JsonValueKind.Object
                && proj.TryGetProperty("restore", out var restore)
                && restore.ValueKind == JsonValueKind.Object
                && restore.TryGetProperty("projectPath", out var restoredProject)
                && restoredProject.ValueKind == JsonValueKind.String
                && project.Equals(restoredProject.GetString(), PathComparison)
            )
                return assets;

            assets.Dispose();
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Validates a local Altinn Studio root for <c>convertPackageReferences</c> mode.</summary>
    internal (string? ErrorCode, string? ErrorMessage, string? NormalizedRoot) ValidateStudioRoot(string? studioRoot)
    {
        if (string.IsNullOrWhiteSpace(studioRoot))
            return (
                "project.studioRootRequired",
                "studioRoot is required when convertPackageReferences is enabled",
                null
            );
        var normalized = Path.GetFullPath(studioRoot);
        if (!Directory.Exists(Path.Combine(normalized, "src", "App")))
            return ("project.studioRootMissingApp", $"studioRoot does not contain src/App: {normalized}", null);
        var relative = Path.GetRelativePath(normalized, Path.GetFullPath(Paths.Source));
        if (relative != "." && (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)))
            return (
                "project.outsideStudioRoot",
                "convertPackageReferences is only valid for apps inside the Altinn Studio repo root",
                null
            );
        return (null, null, normalized);
    }

    internal V9UiBindings ReadBindings()
    {
        AppPath? metadataPath = null;
        FormsApplicationMetadata? metadata = null;
        if (Read(AppPaths.Metadata) is { } metadataFile)
        {
            metadataPath = metadataFile.Path;
            if (metadataFile.TryDecodeUtf8(out var text))
                metadata = FormsApplicationMetadata.Parse(text.Text);
        }

        AppPath? processPath = null;
        FormsProcess? process = null;
        if (Read(AppPaths.Process) is { } processFile)
        {
            processPath = processFile.Path;
            if (processFile.TryDecodeUtf8(out var text))
                process = FormsProcess.TryParse(text.Text);
        }

        return V9UiBindings.From(metadataPath, metadata, processPath, process);
    }

    /// <summary>
    /// Restores and compiles the app against its current packages, validates usability through
    /// <paramref name="validate"/>, records the <c>Semantic analysis</c> step, and retains only
    /// <see cref="SourceCompilation"/> (disposing the MSBuild workspace immediately).
    /// </summary>
    internal Task<Compilation?> HydrateSource(
        UpgradeReport report,
        Func<Compilation?, IReadOnlyList<string>, string?, CancellationToken, string?> validate,
        CancellationToken token
    ) =>
        HydrateSource(
            report,
            async () =>
            {
                using var loaded = await OpenProject(configuration: null, skipRestore: false, token);
                var compilation = await loaded.Project.GetCompilationAsync(token);
                var problem = validate(compilation, loaded.LoadFailures, loaded.RestoreError, token);
                return problem is null ? (compilation, null) : (null, problem);
            },
            token
        );

    internal async Task<Compilation?> HydrateSource(
        UpgradeReport report,
        Func<Task<(Compilation? Compilation, string? Problem)>> hydrate,
        CancellationToken token = default
    )
    {
        const string id = "csharp.analysis";
        const string name = "Semantic analysis";
        using var activity = report.Start(id, name, token);
        var timer = Stopwatch.StartNew();
        Compilation? compilation;
        string? problem;
        try
        {
            (compilation, problem) = await hydrate();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            (compilation, problem) = (null, exception.Message);
        }
        timer.Stop();

        SourceCompilation = problem is null ? compilation : null;
        var finding = problem is null
            ? UpgradeFinding.Checked(
                "analysis.semantic",
                $"Compiled the app against its current packages in {timer.Elapsed.TotalSeconds:0.0}s - detection uses exact symbol information."
            )
            : UpgradeFinding.Warning(
                "analysis.syntax",
                $"Semantic analysis unavailable after {timer.Elapsed.TotalSeconds:0.0}s - falling back to "
                    + $"syntax-based detection ({problem}). The upgrade still runs; detection may over-report."
            );
        var step = new UpgradeStep(id, name, new MigrationResult([finding]));
        activity.End(problem is null ? UpgradeProgressState.Completed : UpgradeProgressState.Unavailable, step);
        return SourceCompilation;
    }

    /// <summary>
    /// Opens the upgraded project in both <c>Debug</c> and <c>Release</c> configurations in parallel for
    /// generated type-name simplification, reusing an already-completed restore when assets are present.
    /// </summary>
    internal async Task<AppTarget> HydrateTarget(
        bool alreadyRestored,
        Func<Compilation?, string?, CancellationToken, string?> validate,
        CancellationToken token
    )
    {
        try
        {
            if (!(alreadyRestored && HasRestoredAssets()) && await Restore(configuration: null, token) is { } error)
                return AppTarget.Unavailable(error);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return AppTarget.Unavailable(exception.Message);
        }

        return await HydrateTarget(
            ["Debug", "Release"],
            (config, ct) => OpenProject(config, skipRestore: true, ct),
            validate,
            token
        );
    }

    internal static async Task<AppTarget> HydrateTarget(
        IReadOnlyList<string> configurations,
        Func<string, CancellationToken, Task<LoadedProject>> openProject,
        Func<Compilation?, string?, CancellationToken, string?> validate,
        CancellationToken token
    )
    {
        async Task<LoadedProject> Load(string configuration)
        {
            token.ThrowIfCancellationRequested();
            return await openProject(configuration, token);
        }

        var tasks = configurations.Select(Load).ToArray();
        LoadedProject[]? loaded = null;
        var completed = false;
        try
        {
            loaded = await Task.WhenAll(tasks);
            for (var i = 0; i < configurations.Count; i++)
            {
                if (loaded[i].LoadFailures.Count > 0)
                    return AppTarget.Unavailable($"{configurations[i]}: {loaded[i].LoadFailures[0]}");
            }

            var compilations = await Task.WhenAll(loaded.Select(p => p.Project.GetCompilationAsync(token)));
            for (var i = 0; i < configurations.Count; i++)
            {
                if (validate(compilations[i], loaded[i].RestoreError, token) is { } reason)
                    return AppTarget.Unavailable($"{configurations[i]}: {reason}");
            }

            completed = true;
            return new AppTarget([.. loaded.Select(p => p.Project)]);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return AppTarget.Unavailable(exception.Message);
        }
        finally
        {
            if (!completed)
            {
                if (loaded is not null)
                {
                    foreach (var project in loaded)
                        project.Dispose();
                }
                else
                {
                    foreach (var task in tasks)
                    {
                        if (task.IsCompletedSuccessfully)
                            task.Result.Dispose();
                    }
                }
            }
        }
    }

    internal async Task<LoadedProject> OpenProject(string? configuration, bool skipRestore, CancellationToken token)
    {
        var restoreError = skipRestore ? null : await Restore(configuration, token);
        MSBuildRegistration.EnsureRegistered();

        // Unsilence assembly resolution so missing unused plain References surface as load failures.
        var properties = new Dictionary<string, string>
        {
            ["ResolveAssemblyReferencesSilent"] = "false",
            ["DesignTimeSilentResolution"] = "false",
            ["HUSKY"] = "0",
        };
        if (configuration is not null)
            properties["Configuration"] = configuration;

        var workspace = MSBuildWorkspace.Create(properties);
        try
        {
            var failures = new List<string>();
            workspace.RegisterWorkspaceFailedHandler(args =>
            {
                if (args.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
                    failures.Add(args.Diagnostic.Message);
            });
            return new LoadedProject(
                await workspace.OpenProjectAsync(ProjectFile, cancellationToken: token),
                failures,
                restoreError
            );
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    internal bool HasRestoredAssets() =>
        Path.GetDirectoryName(Path.GetFullPath(ProjectFile, Root)) is { } dir
        && File.Exists(Path.Combine(dir, "obj", "project.assets.json"));

    private async Task<string?> Restore(string? configuration, CancellationToken token)
    {
        var (output, exitCode) = await DotnetRestore.Run(Root, ProjectFile, configuration, token);
        if (exitCode == 0)
            return null;
        var diagnostic = DotnetRestore.FindError(output);
        return $"dotnet restore exited with {exitCode}{(diagnostic is null ? "" : $": {diagnostic}")}";
    }

    private static bool MatchesPattern(string fileName, string pattern) =>
        pattern == "*" || FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase: true);

    private string? ResolveParentBoundary(string normalizedSource, string? studioRoot)
    {
        if (!string.IsNullOrWhiteSpace(studioRoot))
        {
            var normalizedStudio = Path.TrimEndingDirectorySeparator(Path.GetFullPath(studioRoot));
            if (IsWithinBoundary(normalizedSource, normalizedStudio, PathComparison))
                return normalizedStudio;
        }

        for (var dir = Path.GetDirectoryName(normalizedSource); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var gitPath = Path.Combine(dir, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath))
                return Path.TrimEndingDirectorySeparator(dir);
        }
        return null;
    }

    private static bool IsWithinBoundary(string directory, string boundary, StringComparison comparison)
    {
        var normalized = Path.TrimEndingDirectorySeparator(directory);
        return string.Equals(normalized, boundary, comparison)
            || normalized.StartsWith(boundary + Path.DirectorySeparatorChar, comparison);
    }

    private static bool SameExistingFile(string first, string second)
    {
        var firstSpelling = ExistingSpelling(first);
        return firstSpelling is not null && firstSpelling == ExistingSpelling(second) && File.Exists(firstSpelling);
    }

    private static string? ExistingSpelling(string path)
    {
        try
        {
            var root =
                Path.GetPathRoot(path) ?? throw new ArgumentException("Expected an absolute file path.", nameof(path));
            var current = OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root;
            foreach (
                var component in path[root.Length..]
                    .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
            )
            {
                var entries = Directory
                    .EnumerateFileSystemEntries(current)
                    .Where(entry =>
                        string.Equals(Path.GetFileName(entry), component, StringComparison.OrdinalIgnoreCase)
                    )
                    .ToArray();
                var spelling =
                    entries.FirstOrDefault(entry => Path.GetFileName(entry) == component)
                    ?? (entries.Length == 1 ? entries[0] : null);
                if (spelling is null)
                    return null;
                current = spelling;
            }
            return current;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether a path built from <paramref name="name"/> stays a single folder directly under a parent.</summary>
    internal static bool IsPlainFolderName(string name) => AppPath.IsSingleSegment(name);
}

/// <summary>Owns an MSBuild workspace as long as its project is needed for semantic analysis or editing.</summary>
internal sealed record LoadedProject(Project Project, IReadOnlyList<string> LoadFailures, string? RestoreError)
    : IDisposable
{
    public void Dispose() => Project.Solution.Workspace.Dispose();
}

/// <summary>Target configurations and their workspaces, retained until post-rewrite simplification finishes.</summary>
internal sealed record AppTarget(IReadOnlyList<Project> Projects, string? Problem = null) : IDisposable
{
    public static AppTarget Unavailable(string problem) => new([], problem);

    public void Dispose()
    {
        foreach (var workspace in Projects.Select(p => p.Solution.Workspace).Distinct())
            workspace.Dispose();
    }
}

/// <summary>Strict UTF-8 decoded text along with whether the source carried a UTF-8 BOM.</summary>
internal readonly record struct Utf8Text(string Text, bool HadBom);

/// <summary>A file read from the upgrade workspace, carrying its canonical <see cref="AppPath"/> and exact bytes.</summary>
internal sealed class AppFile(AppPath path, byte[] bytes)
{
    internal AppPath Path => path;
    internal string RelativePath => path.Value;
    internal ReadOnlyMemory<byte> Bytes => bytes;

    internal bool TryDecodeUtf8(out Utf8Text decoded) => TryDecodeUtf8(bytes, out decoded);

    internal UpgradeEvidence Evidence(int line = 0, string symbol = "") => UpgradeEvidence.File(path, line, symbol);

    internal WorkspaceEdit.WriteFile Replace(byte[] proposed) => WorkspaceEdit.Replace(path, bytes, proposed);

    internal WorkspaceEdit.WriteFile ReplaceUtf8(string proposedText) => ReplaceSource(path, bytes, proposedText);

    internal WorkspaceEdit.DeleteFile Delete() => WorkspaceEdit.Delete(path, bytes);

    internal static bool TryDecodeUtf8(ReadOnlySpan<byte> content, out Utf8Text decoded)
    {
        if (AppFileText.TryDecode(content, out var text, out var hadBom))
        {
            decoded = new Utf8Text(text, hadBom);
            return true;
        }
        decoded = default;
        return false;
    }

    /// <summary>Uses the actual input as the JSON formatting baseline, preserving BOM and newlines.</summary>
    internal static WorkspaceEdit.WriteFile ReplaceJson(AppPath path, string updated, string original, bool hadBom)
    {
        // Only normalize CRLF and LF. Unicode line separators may be part of JSON string values.
        var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var text = updated.TrimEnd('\r', '\n').Replace("\r\n", "\n", StringComparison.Ordinal);
        text = JsonFormatting.Preserve(
            original.TrimEnd('\r', '\n').Replace("\r\n", "\n", StringComparison.Ordinal),
            text
        );
        if (newline == "\r\n")
            text = text.Replace("\n", newline, StringComparison.Ordinal);
        if (original.EndsWith('\n'))
            text += newline;
        return WorkspaceEdit.Replace(path, AppFileText.Encode(original, hadBom), AppFileText.Encode(text, hadBom));
    }

    internal static WorkspaceEdit.WriteFile ReplaceText(AppPath path, string original, string updated, bool hadBom) =>
        WorkspaceEdit.Replace(path, AppFileText.Encode(original, hadBom), AppFileText.Encode(updated, hadBom));

    internal static WorkspaceEdit.WriteFile ReplaceSource(AppPath path, byte[] original, string updated) =>
        ReplaceEncoded(path, original, updated, original.AsSpan().StartsWith(Encoding.UTF8.Preamble));

    // The v9 C# rewriters have always emitted UTF-8 without a preamble. Only rewritten files
    // use this policy. Other document types keep their original encoding.
    internal static WorkspaceEdit.WriteFile RewriteCSharp(AppPath path, byte[] original, string updated) =>
        ReplaceEncoded(path, original, updated, withBom: false);

    private static WorkspaceEdit.WriteFile ReplaceEncoded(AppPath path, byte[] original, string updated, bool withBom)
    {
        if (!AppFileText.IsValidUtf8(original))
            throw new InvalidDataException($"Save {path.Value} as UTF-8 before upgrading.");
        return WorkspaceEdit.Replace(path, original, AppFileText.Encode(updated, withBom));
    }
}
