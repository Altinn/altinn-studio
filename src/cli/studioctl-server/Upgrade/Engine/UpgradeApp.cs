using System.Diagnostics;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Platform;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Live handle to the app during one upgrade run: combines the pure read-side domain description,
/// revision-checked workspace file access, and lazy Roslyn/MSBuild hydration for source and target phases.
/// </summary>
internal sealed class UpgradeApp
{
    private AppDescription? _description;

    private UpgradeApp(string root, CheckoutPaths paths, AppDescription? description)
    {
        Root = root;
        Paths = paths;
        ProjectFile = Path.Combine(root, AppPaths.Project);
        _description = description;
    }

    internal static UpgradeApp From(UpgradeWorkspace workspace) =>
        new(workspace.Root, workspace.Paths, workspace.Source.Description);

    internal static UpgradeApp Open(string root) => new(root, new CheckoutPaths(root, root), description: null);

    internal string Root { get; }
    internal string ProjectFile { get; }
    internal CheckoutPaths Paths { get; }
    internal AppDescription Description => _description ??= UpgradeWorkspace.ReadDescription(Root);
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
        Create(relativePath, TextContent.From(content).Encode());

    internal V9UiBindings ReadBindings()
    {
        AppPath? metadataPath = null;
        FormsApplicationMetadata? metadata = null;
        if (Read(AppPaths.Metadata) is { } metadataFile)
        {
            metadataPath = ObservedPath(metadataFile.RelativePath);
            if (metadataFile.TryDecodeUtf8(out var text))
                metadata = FormsApplicationMetadata.Parse(text.Text);
        }

        AppPath? processPath = null;
        FormsProcess? process = null;
        if (Read(AppPaths.Process) is { } processFile)
        {
            processPath = ObservedPath(processFile.RelativePath);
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

    private static AppPath ObservedPath(string relative) =>
        AppPath.TryParse(relative, out var path)
            ? path
            : throw new InvalidDataException($"Invalid app document path: {relative}");

    // Standalone layout transformations also accept the App directory itself. Select the
    // boundary before looking for UI documents, even if the repository has a sibling ui folder.
    internal static string UiDirectory(string folder)
    {
        var directory = new DirectoryInfo(folder);
        var project = directory.Name == AppPaths.App && !Directory.Exists(Path.Combine(folder, AppPaths.App));
        return Path.GetFullPath(Path.Combine(folder, project ? AppPaths.ProjectRelative(AppPaths.Ui) : AppPaths.Ui));
    }

    internal static string? Find(string repository, string path) =>
        UpgradeWorkspace.ResolveExistingPath(repository, path);

    /// <summary>Whether a path built from <paramref name="name"/> stays a single folder directly under a parent.</summary>
    internal static bool IsPlainFolderName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\']) < 0;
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

    internal WorkspaceEdit.DeleteFile Delete() => WorkspaceEdit.Delete(fullPath, bytes);

    internal static bool TryDecodeUtf8(ReadOnlySpan<byte> content, out Utf8Text decoded)
    {
        if (TextContent.TryDecode(content, out var text))
        {
            decoded = new Utf8Text(text.Value, text.HasBom);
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
        return WorkspaceEdit.Replace(
            path,
            TextContent.From(original, hadBom).Encode(),
            TextContent.From(text, hadBom).Encode()
        );
    }

    /// <summary>Replaces the text that was read, keeping whether it had a byte order mark.</summary>
    internal static WorkspaceEdit.WriteFile ReplaceText(string path, TextContent original, string updated) =>
        WorkspaceEdit.Replace(path, original.Encode(), original.WithText(updated).Encode());

    internal static WorkspaceEdit.WriteFile ReplaceText(string path, string original, string updated, bool hadBom) =>
        WorkspaceEdit.Replace(
            path,
            TextContent.From(original, hadBom).Encode(),
            TextContent.From(updated, hadBom).Encode()
        );

    internal static WorkspaceEdit.WriteFile ReplaceSource(string path, byte[] original, string updated) =>
        ReplaceEncoded(path, original, updated, original.AsSpan().StartsWith(Encoding.UTF8.Preamble));

    // The v9 C# rewriters have always emitted UTF-8 without a preamble. Only rewritten files
    // use this policy. Other document types keep their original encoding.
    internal static WorkspaceEdit.WriteFile RewriteCSharp(string path, byte[] original, string updated) =>
        ReplaceEncoded(path, original, updated, withBom: false);

    private static WorkspaceEdit.WriteFile ReplaceEncoded(string path, byte[] original, string updated, bool withBom)
    {
        if (!TextContent.IsValidUtf8(original))
            throw new InvalidDataException($"Save {path} as UTF-8 before upgrading.");
        return WorkspaceEdit.Replace(path, original, TextContent.From(updated, withBom).Encode());
    }
}
