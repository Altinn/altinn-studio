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
    private readonly Lazy<AppDescription> _description;
    private ApplicationMetadataFile? _metadata;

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

    internal WorkspaceEdit.WriteFile Create(string relativePath, byte[] content) =>
        WorkspaceEdit.Create(UpgradeWorkspace.ResolvePath(Root, relativePath), content);

    internal WorkspaceEdit.WriteFile Create(string relativePath, string content) =>
        Create(relativePath, AppFileText.Encode(content));

    internal async Task<ApplicationMetadataFile?> ReadMetadata(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = Find(Root, AppPaths.Metadata);
        return file is null ? null : ObserveMetadata(file, await File.ReadAllBytesAsync(file, token));
    }

    internal ApplicationMetadataFile? ReadMetadata() =>
        Find(Root, AppPaths.Metadata) is { } file ? ObserveMetadata(file, File.ReadAllBytes(file)) : null;

    internal V9UiBindings ReadBindings()
    {
        var metadata = ReadMetadata();
        AppFilePath? processPath = null;
        FormsProcess? process = null;
        if (Find(Root, AppPaths.Process) is { } processFile)
        {
            processPath = ObservedPath(processFile);
            if (AppFileText.TryDecode(File.ReadAllBytes(processFile), out var text, out _))
                process = FormsProcess.TryParse(text);
        }

        return V9UiBindings.From(metadata?.Path, metadata?.Document, processPath, process);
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
            : UpgradeFinding.Review(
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

    private ApplicationMetadataFile ObserveMetadata(string file, byte[] bytes)
    {
        if (_metadata is null || !_metadata.Matches(bytes))
            _metadata = new ApplicationMetadataFile(Root, ObservedPath(file), bytes);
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

    internal static string? Find(string repository, string path) =>
        UpgradeWorkspace.ResolveExistingPath(repository, path);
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

/// <summary>A file read from the upgrade workspace, carrying the exact bytes needed for revision-checked edits.</summary>
internal sealed class AppFile(string relativePath, string fullPath, byte[] bytes)
{
    internal string RelativePath => relativePath;
    internal string FullPath => fullPath;
    internal ReadOnlyMemory<byte> Bytes => bytes;

    internal bool TryDecodeUtf8(out Utf8Text decoded) => TryDecodeUtf8(bytes, out decoded);

    internal UpgradeEvidence Evidence(int line = 0, string symbol = "") =>
        UpgradeEvidence.File(relativePath, line, symbol);

    internal WorkspaceEdit.WriteFile Replace(byte[] proposed) => WorkspaceEdit.Replace(fullPath, bytes, proposed);

    internal WorkspaceEdit.WriteFile ReplaceUtf8(string proposedText) => ReplaceSource(fullPath, bytes, proposedText);

    internal WorkspaceEdit.WriteFile ReplaceJson(string updated, Utf8Text original) =>
        ReplaceJson(fullPath, updated, original.Text, original.HadBom);

    internal WorkspaceEdit.WriteFile ReplaceCSharp(string updated) => RewriteCSharp(fullPath, bytes, updated);

    internal WorkspaceEdit.DeleteFile Delete() => WorkspaceEdit.Delete(fullPath, bytes);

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
    internal static WorkspaceEdit.WriteFile ReplaceJson(string path, string updated, string original, bool hadBom)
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

    internal static WorkspaceEdit.WriteFile ReplaceText(string path, string original, string updated, bool hadBom) =>
        WorkspaceEdit.Replace(path, AppFileText.Encode(original, hadBom), AppFileText.Encode(updated, hadBom));

    internal static WorkspaceEdit.WriteFile ReplaceSource(string path, byte[] original, string updated) =>
        ReplaceEncoded(path, original, updated, original.AsSpan().StartsWith(Encoding.UTF8.Preamble));

    // The v9 C# rewriters have always emitted UTF-8 without a preamble. Only rewritten files
    // use this policy. Other document types keep their original encoding.
    internal static WorkspaceEdit.WriteFile RewriteCSharp(string path, byte[] original, string updated) =>
        ReplaceEncoded(path, original, updated, withBom: false);

    private static WorkspaceEdit.WriteFile ReplaceEncoded(string path, byte[] original, string updated, bool withBom)
    {
        if (!AppFileText.IsValidUtf8(original))
            throw new InvalidDataException($"Save {path} as UTF-8 before upgrading.");
        return WorkspaceEdit.Replace(path, original, AppFileText.Encode(updated, withBom));
    }
}

/// <summary>One observed <c>applicationmetadata.json</c> file, carrying its parsed domain model and original bytes.</summary>
internal sealed class ApplicationMetadataFile
{
    private readonly byte[] _content;
    private readonly string _file;

    internal ApplicationMetadataFile(string root, AppFilePath path, byte[] content)
    {
        if (!path.Is(AppPaths.Metadata))
            throw new ArgumentException("Expected the app metadata path.", nameof(path));

        Path = path;
        _file = System.IO.Path.Combine(root, path.Value);
        _content = content;
        if (AppFileText.TryDecode(content, out var text, out _))
            Document = FormsApplicationMetadata.Parse(text);
        else
            InvalidEncoding = true;
    }

    internal AppFilePath Path { get; }
    internal FormsApplicationMetadata? Document { get; }
    internal bool InvalidEncoding { get; }

    internal bool Matches(ReadOnlySpan<byte> content) => content.SequenceEqual(_content);

    internal WorkspaceEdit.WriteFile Replace(string text) => AppFile.ReplaceSource(_file, [.. _content], text);

    internal static FormsApplicationMetadata? Parse(ReadOnlySpan<byte> bytes) =>
        AppFileText.TryDecode(bytes, out var text, out _) ? FormsApplicationMetadata.Parse(text) : null;
}
