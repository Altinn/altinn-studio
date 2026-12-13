using System.Diagnostics;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Live handle to the app during one upgrade run: combines the pure read-side domain description,
/// revision-checked workspace file access, and lazy Roslyn/MSBuild hydration for source and target phases.
/// </summary>
internal sealed class UpgradeApp : AppSource
{
    private static readonly string[] _msbuildFiles =
    [
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
        "Directory.Build.rsp",
    ];

    private readonly Lazy<AppDescription> _description;
    private MetadataRevision? _metadata;
    private LayoutSetRevision? _layoutSets;

    private UpgradeApp(string root, CheckoutPaths paths, Lazy<AppDescription> description)
    {
        Root = root;
        Paths = paths;
        ProjectFile = Path.Combine(root, AppPaths.Project);
        _description = description;
    }

    internal static UpgradeApp From(UpgradeWorkspace workspace) =>
        new(workspace.Root, workspace.Paths, new Lazy<AppDescription>(() => workspace.Source.Description));

    internal static UpgradeApp Open(string root) =>
        new(
            root,
            new CheckoutPaths(root, root),
            new Lazy<AppDescription>(() => UpgradeWorkspace.ReadDescription(root))
        );

    internal string Root { get; }
    internal string ProjectFile { get; }
    internal CheckoutPaths Paths { get; }
    internal AppDescription Description => _description.Value;
    internal Compilation? SourceCompilation { get; private set; }

    internal async Task<AppFile?> Read(string relativePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Find(Root, relativePath) is { } file
            ? new AppFile(
                Path.GetRelativePath(Root, file).Replace(Path.DirectorySeparatorChar, '/'),
                file,
                await File.ReadAllBytesAsync(file, token)
            )
            : null;
    }

    internal AppFile? Read(string relativePath) =>
        Find(Root, relativePath) is { } file
            ? new AppFile(
                Path.GetRelativePath(Root, file).Replace(Path.DirectorySeparatorChar, '/'),
                file,
                File.ReadAllBytes(file)
            )
            : null;

    internal DocumentEdit Create(string relativePath, byte[] content) =>
        new(SafePath.Resolve(Root, relativePath), null, content);

    internal DocumentEdit Create(string relativePath, string content) =>
        Create(relativePath, Encoding.UTF8.GetBytes(content));

    internal async Task<MetadataRevision?> ReadMetadata(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = Find(Root, AppPaths.Metadata);
        return file is null ? null : ObserveMetadata(file, await File.ReadAllBytesAsync(file, token));
    }

    internal MetadataRevision? ReadMetadata() =>
        Find(Root, AppPaths.Metadata) is { } file ? ObserveMetadata(file, File.ReadAllBytes(file)) : null;

    internal LayoutSetRevision? ReadLayoutSets()
    {
        var file = Path.Combine(UiDirectory(Root), AppPaths.LayoutSetsFileName);
        if (!File.Exists(file))
            return null;

        var bytes = File.ReadAllBytes(file);
        if (_layoutSets is null || !_layoutSets.Matches(bytes))
            _layoutSets = new LayoutSetRevision(bytes);
        return _layoutSets;
    }

    internal V9UiBindings ReadBindings()
    {
        var reader = new V9UiBindingReader();
        if (ReadMetadata() is { } revision)
            reader.ReadMetadata(revision.Path, revision.Document);
        if (Find(Root, AppPaths.Process) is { } process)
            reader.Read(ObservedPath(process), File.ReadAllBytes(process));
        return reader.Build();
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
        using var activity = report.Start(UpgradePhase.Analyze, UpgradeOperation.CompileSource, token, id);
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
            : UpgradeFinding.Review(
                "analysis.syntax",
                $"Semantic analysis unavailable after {timer.Elapsed.TotalSeconds:0.0}s - falling back to "
                    + $"syntax-based detection ({problem}). The upgrade still runs; detection may over-report."
            );
        var step = new UpgradeStep(id, "Semantic analysis", new MigrationResult([finding]));
        activity.End(problem is null ? UpgradeActivityState.Completed : UpgradeActivityState.Unavailable, step: step);
        return SourceCompilation;
    }

    /// <summary>
    /// Opens the upgraded project for generated type-name simplification. When neither the project
    /// nor enclosing MSBuild build files condition on <c>Configuration</c> or custom <c>&lt;Import&gt;</c>s,
    /// only <c>Debug</c> is opened and an already-completed restore is reused.
    /// </summary>
    internal Task<AppTarget> HydrateTarget(
        bool alreadyRestored,
        Func<Compilation?, string?, CancellationToken, string?> validate,
        CancellationToken token
    )
    {
        var usesConfig = UsesConfigurationCondition();
        return HydrateTarget(
            usesConfig ? ["Debug", "Release"] : ["Debug"],
            (config, ct) => OpenProject(config, skipRestore: alreadyRestored && !usesConfig, ct),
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
        var loaded = new List<LoadedProject>();
        var completed = false;
        try
        {
            foreach (var configuration in configurations)
            {
                token.ThrowIfCancellationRequested();
                var project = await openProject(configuration, token);
                loaded.Add(project);
                if (project.LoadFailures.Count > 0)
                    return AppTarget.Unavailable($"{configuration}: {project.LoadFailures[0]}");
                var compilation = await project.Project.GetCompilationAsync(token);
                if (validate(compilation, project.RestoreError, token) is { } reason)
                    return AppTarget.Unavailable($"{configuration}: {reason}");
            }

            completed = true;
            return new AppTarget([.. loaded.Select(p => p.Project)]);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return AppTarget.Unavailable(exception.Message);
        }
        finally
        {
            if (!completed)
                foreach (var project in loaded)
                    project.Dispose();
        }
    }

    internal async Task<LoadedProject> OpenProject(string? configuration, bool skipRestore, CancellationToken token)
    {
        var restoreError = skipRestore && HasRestoredAssets() ? null : await Restore(configuration, token);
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

    internal bool UsesConfigurationCondition() => UsesConfigurationCondition(Root, ProjectFile);

    internal static bool UsesConfigurationCondition(string root, string projectFile)
    {
        var fullRoot = Path.GetFullPath(root);
        var fullProject = Path.GetFullPath(projectFile, fullRoot);
        if (!File.Exists(fullProject))
            return true;

        try
        {
            var files = new List<string> { fullProject };
            for (var dir = Path.GetDirectoryName(fullProject); dir is not null; dir = Path.GetDirectoryName(dir))
            {
                var rel = Path.GetRelativePath(fullRoot, dir);
                if (rel != "." && (rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel)))
                    break;
                files.AddRange(
                    Directory
                        .EnumerateFiles(dir)
                        .Where(f => _msbuildFiles.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                );
                if (rel == ".")
                    break;
            }
            return files.Any(f =>
            {
                var text = File.ReadAllText(f);
                return text.Contains("Configuration", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("<Import", StringComparison.OrdinalIgnoreCase);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private async Task<string?> Restore(string? configuration, CancellationToken token)
    {
        var (output, exitCode) = await DotnetRestore.Run(Root, ProjectFile, configuration, token);
        if (exitCode == 0)
            return null;
        var diagnostic = DotnetRestore.FindError(output);
        return $"dotnet restore exited with {exitCode}{(diagnostic is null ? "" : $": {diagnostic}")}";
    }

    private MetadataRevision ObserveMetadata(string file, byte[] bytes)
    {
        if (_metadata is null || !_metadata.Matches(bytes))
            _metadata = new MetadataRevision(Root, ObservedPath(file), bytes);
        return _metadata;
    }

    private AppFilePath ObservedPath(string file)
    {
        var relative = Path.GetRelativePath(Root, file).Replace(Path.DirectorySeparatorChar, '/');
        return TryCreatePath(relative, out var path)
            ? path
            : throw new InvalidDataException($"Invalid app document path: {relative}");
    }

    // Standalone layout transformations also accept the App directory itself. Select the
    // boundary before looking for UI documents, even if the repository has a sibling ui folder.
    internal static string UiDirectory(string folder)
    {
        var directory = new DirectoryInfo(folder);
        var project = directory.Name == AppPaths.App && !Directory.Exists(Path.Combine(folder, AppPaths.App));
        return Path.Combine(folder, project ? AppPaths.ProjectRelative(AppPaths.Ui) : AppPaths.Ui);
    }

    // Use the same BOM detection as File.ReadAllText while retaining the exact input for an edit.
    internal static string DecodeText(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content, writable: false));
        return reader.ReadToEnd();
    }

    internal static string? Find(string repository, string path) => SafePath.ResolveExisting(repository, path);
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

/// <summary>A file read from the upgrade workspace, carrying the exact bytes needed for a revision-checked edit.</summary>
internal sealed class AppFile(string relativePath, string fullPath, byte[] bytes)
{
    internal string RelativePath => relativePath;
    internal string FullPath => fullPath;
    internal ReadOnlyMemory<byte> Bytes => bytes;
    internal string Text => UpgradeApp.DecodeText(bytes);

    internal UpgradeEvidence Evidence(int line = 0, string symbol = "") =>
        UpgradeEvidence.File(relativePath, line, symbol);

    internal DocumentEdit Replace(byte[] proposed) => new(fullPath, bytes, proposed);

    internal DocumentEdit Replace(string proposedText) => new(fullPath, bytes, Encoding.UTF8.GetBytes(proposedText));

    internal DocumentEdit Delete() => new(fullPath, bytes, null);
}

/// <summary>The mapping used to select a model and the exact bytes a folder conversion may retire.</summary>
internal sealed class LayoutSetRevision
{
    private readonly byte[] _content;

    internal LayoutSetRevision(byte[] content)
    {
        _content = content;
        try
        {
            Document = V8LayoutSets.Parse(Utf8TextFile.Decode(content).Text, out var error);
            if (Document is null && error != default)
                Diagnostic = error.ToString();
        }
        catch (DecoderFallbackException)
        {
            InvalidEncoding = true;
        }
    }

    internal V8LayoutSets? Document { get; }
    internal string? Diagnostic { get; }
    internal bool InvalidEncoding { get; }

    internal bool Matches(ReadOnlySpan<byte> content) => content.SequenceEqual(_content);

    internal DocumentEdit Retire() => new(AppPaths.LayoutSetsFileName, [.. _content], null);
}
