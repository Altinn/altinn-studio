using System.Collections.Concurrent;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Platform;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

namespace Altinn.Studio.Cli.Upgrade;

// A project on a newer app library can compile even when its semantics cannot guide the migrations.
internal sealed record ProjectAnalysis(CSharpProject? Project, PackageUsage? Packages);

internal sealed class PackageUsage
{
    private readonly ILookup<string, string>? _precomputed;
    private readonly CSharpCompilation? _compilation;
    private readonly IReadOnlyList<SyntaxTree>? _appCode;

    public PackageUsage(ResolvedPackages graph, ILookup<string, string> usedAssemblies)
    {
        Graph = graph;
        _precomputed = usedAssemblies;
    }

    private PackageUsage(ResolvedPackages graph, CSharpCompilation compilation, IReadOnlyList<SyntaxTree> appCode)
    {
        Graph = graph;
        _compilation = compilation;
        _appCode = appCode;
    }

    public ResolvedPackages Graph { get; }

    internal static PackageUsage? From(
        ResolvedPackages? packages,
        CSharpCompilation compilation,
        IEnumerable<SyntaxTree> appCode,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        return packages is null ? null : new PackageUsage(packages, compilation, [.. appCode]);
    }

    /// <summary>
    /// Finds which assemblies from <paramref name="candidatePackages"/> (not already present in
    /// <paramref name="retainedAssemblies"/>) the app's source code binds to. Avoids scanning all trees when no
    /// transitive packages are candidates for being lost.
    /// </summary>
    internal ILookup<string, string> FindUsedAssemblies(
        IReadOnlySet<string> candidatePackages,
        IReadOnlySet<string> retainedAssemblies,
        CancellationToken token
    )
    {
        if (_precomputed is not null)
            return _precomputed;
        if (candidatePackages.Count == 0 || _compilation is null || _appCode is null || _appCode.Count == 0)
            return EmptyLookup();

        var assemblies = new Dictionary<IAssemblySymbol, (string Package, string File)>(SymbolEqualityComparer.Default);
        foreach (var reference in _compilation.References.OfType<PortableExecutableReference>())
        {
            if (
                reference.FilePath is { } path
                && Graph.CompileAssets.TryGetValue(path, out var id)
                && candidatePackages.Contains(id)
                && !retainedAssemblies.Contains(Path.GetFileName(path))
                && _compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly
            )
                assemblies[assembly] = (id, Path.GetFileName(path));
        }

        if (assemblies.Count == 0)
            return EmptyLookup();

        // Even if the app has compile errors, individual names can still bind to a package assembly.
        var used = new ConcurrentDictionary<(string Package, string File), byte>();
        Parallel.ForEach(
            _appCode,
            new ParallelOptions { CancellationToken = token },
            (tree, state) =>
            {
                if (used.Count == assemblies.Count)
                {
                    state.Stop();
                    return;
                }

                var model = _compilation.GetSemanticModel(tree);
                foreach (var name in tree.GetRoot(token).DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    if (
                        model.GetSymbolInfo(name, token).Symbol?.ContainingAssembly is { } assembly
                        && assemblies.TryGetValue(assembly, out var asset)
                    )
                    {
                        used.TryAdd(asset, 0);
                        if (used.Count == assemblies.Count)
                        {
                            state.Stop();
                            return;
                        }
                    }
                }
            }
        );

        return used.Keys.ToLookup(asset => asset.Package, asset => asset.File, StringComparer.OrdinalIgnoreCase);
    }

    private static ILookup<string, string> EmptyLookup() =>
        Array
            .Empty<(string Package, string File)>()
            .ToLookup(a => a.Package, a => a.File, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// A project as MSBuild loaded it: its compilation with the code that was in the folder, the same as a
/// <see cref="CSharpProject"/> for the code of any snapshot, and what MSBuild and the restore said went wrong. A
/// project can load with things wrong, and whether it can be used then is for the caller to say.
/// </summary>
internal sealed record LoadedCSharpProject(
    CSharpCompilation? Compilation,
    ProjectAnalysis Analysis,
    ValueList<string> Failures
);

/// <summary>Loads the project of an app from the private folder of an upgrade: a restore, and then MSBuild.</summary>
internal static class CSharpProjectLoader
{
    /// <param name="folder">The folder that has the app.</param>
    /// <param name="projectFile">The project file.</param>
    /// <param name="code">Where the code of the app is. What else the project compiles is code the build adds.</param>
    /// <param name="token">Stops the restore and the load.</param>
    public static async Task<LoadedCSharpProject> Load(
        AppFolder folder,
        AppPath projectFile,
        FilePattern code,
        CancellationToken token
    )
    {
        var failures = new List<string>();
        var restore = await Dotnet.Restore(folder, projectFile, [], token);
        if (restore.Error is { } restoreError)
            failures.Add(restoreError);

        MSBuildRegistration.EnsureRegistered();
        using var workspace = MSBuildWorkspace.Create(
            new Dictionary<string, string>
            {
                // A reference the project names and MSBuild cannot find is a failure to hear of, not to pass over.
                ["ResolveAssemblyReferencesSilent"] = "false",
                ["DesignTimeSilentResolution"] = "false",
                ["HUSKY"] = "0",
            }
        );
        var loadFailures = new List<string>();
        using var listening = workspace.RegisterWorkspaceFailedHandler(failed =>
        {
            if (failed.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
                lock (loadFailures)
                    loadFailures.Add(failed.Diagnostic.Message);
        });
        var project = await workspace.OpenProjectAsync(folder.File(projectFile), cancellationToken: token);
        var compilation = await project.GetCompilationAsync(token) as CSharpCompilation;
        lock (loadFailures)
            failures.InsertRange(0, loadFailures);
        if (compilation is null)
            return new LoadedCSharpProject(null, new ProjectAnalysis(null, null), [.. failures]);

        var appCode = compilation
            .SyntaxTrees.Select(tree => (Tree: tree, Path: folder.AppFile(tree.FilePath)))
            .Where(file => file.Path is { } path && code.Matches(path, ignoreCase: true))
            .ToList();
        var compiled = appCode.Select(file => file.Path).ToHashSet();
        var notCompiled = folder
            .Files.Where(path => code.Matches(path, ignoreCase: true) && !compiled.Contains(path))
            .ToHashSet();
        var sourceTrees = new Dictionary<AppPath, (AppFileContent Content, SyntaxTree Tree)>(appCode.Count);
        foreach (var (tree, path) in appCode)
        {
            if (
                path is not null
                && folder.Snapshot.Find(path)?.Content is { } content
                && CSharpDocument.IsUnicode(content.Bytes.Span)
            )
                sourceTrees[path] = (content, tree.WithFilePath(path.Value));
        }

        return new LoadedCSharpProject(
            compilation,
            new ProjectAnalysis(
                new CSharpProject(
                    project.ParseOptions as CSharpParseOptions ?? CSharpDocument.WithoutProject,
                    compilation.RemoveSyntaxTrees(appCode.Select(file => file.Tree)),
                    notCompiled,
                    sourceTrees
                ),
                PackageUsage.From(restore.Packages, compilation, appCode.Select(file => file.Tree), token)
            ),
            [.. failures]
        );
    }
}
