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

internal sealed record PackageUsage(ResolvedPackages Graph, IReadOnlySet<string> Used)
{
    internal static PackageUsage? From(
        ResolvedPackages? packages,
        CSharpCompilation compilation,
        IEnumerable<SyntaxTree> appCode,
        CancellationToken token
    )
    {
        // Roslyn can return every reference when the compilation has errors.
        if (packages is null || compilation.GetDiagnostics(token).Any(d => d.Severity == DiagnosticSeverity.Error))
            return null;

        var assemblies = new Dictionary<IAssemblySymbol, string>(SymbolEqualityComparer.Default);
        foreach (var reference in compilation.GetUsedAssemblyReferences(token).OfType<PortableExecutableReference>())
        {
            if (
                reference.FilePath is { } path
                && packages.CompileAssets.TryGetValue(path, out var id)
                && compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly
            )
                assemblies[assembly] = id;
        }

        // Roslyn includes dependencies of referenced libraries. A library can use a package without
        // a single name in the app binding to it.
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tree in appCode)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var name in tree.GetRoot(token).DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (
                    model.GetSymbolInfo(name, token).Symbol?.ContainingAssembly is { } assembly
                    && assemblies.TryGetValue(assembly, out var id)
                )
                    used.Add(id);
            }
        }
        return new PackageUsage(packages, used);
    }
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
        return new LoadedCSharpProject(
            compilation,
            new ProjectAnalysis(
                new CSharpProject(
                    project.ParseOptions as CSharpParseOptions ?? CSharpDocument.WithoutProject,
                    compilation.RemoveSyntaxTrees(appCode.Select(file => file.Tree)),
                    notCompiled
                ),
                PackageUsage.From(restore.Packages, compilation, appCode.Select(file => file.Tree), token)
            ),
            [.. failures]
        );
    }
}
