using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// A narrow rewrite of one code pattern found in deployed v8 apps that v9 refuses or breaks. A scenario matches
/// exactly the shape it was written for and leaves every other shape alone, silently: it is not a detector. The doc
/// comment on each says what it matches, what it rewrites, why that is safe, and where it was seen. Register it in
/// <see cref="KnownScenarios.All"/>; delete it by deleting its file, that line, and its test file.
/// </summary>
internal interface IKnownScenario
{
    /// <summary>
    /// Rewrites every match and reports each rewrite; <see cref="ScenarioResult.Empty"/> when nothing matches.
    /// Only called when the app's v8 project loaded; a file without semantics is skipped.
    /// </summary>
    ScenarioResult Apply(IReadOnlyList<CSharpSource> files);
}

/// <summary>The findings and rewritten syntax trees produced by one known scenario.</summary>
internal sealed record ScenarioResult(
    IReadOnlyList<Finding> Findings,
    IReadOnlyDictionary<AppPath, CompilationUnitSyntax> Rewrites
)
{
    public static readonly ScenarioResult Empty = new([], new Dictionary<AppPath, CompilationUnitSyntax>());
}

/// <summary>Applies the known scenarios to the app's C# source when the v8 project is loaded.</summary>
internal sealed class KnownScenarios : IMigration
{
    /// <summary>Every known scenario, in run order. One line per scenario.</summary>
    public static readonly IReadOnlyList<IKnownScenario> All =
    [
        new UnlockWriteRelockInProcessDataRead(),
        new UserIdFromHttpContextInCallbackCode(),
    ];

    private readonly IReadOnlyList<IKnownScenario> _scenarios;

    public KnownScenarios()
        : this(All) { }

    /// <summary>Some of the scenarios, for a test of one.</summary>
    internal KnownScenarios(params IReadOnlyList<IKnownScenario> scenarios) => _scenarios = scenarios;

    public string Id => "csharp.knownScenarios";
    public string Name => "Known scenarios";
    public string CleanMessage => "No code matches a known scenario";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Needs(V8Code.Analysis);
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            if (run.Get(project)?.Project is not { } v8Project)
            {
                run.Report(
                    Finding.Unchanged(
                        "csharp.rewrite.scenariosNotChecked",
                        "Not checked without the app's v8 compilation"
                    )
                );
                return;
            }

            var opened = run.Open(code);
            var byPath = opened.ToDictionary(file => file.Path);
            List<CSharpSource> current =
            [
                .. opened.Select(file => new CSharpSource(file.Path, file.Root, file.Semantics)),
            ];

            for (var index = 0; index < _scenarios.Count; index++)
            {
                var result = _scenarios[index].Apply(current);
                foreach (var finding in result.Findings)
                    run.Report(finding);

                if (result.Rewrites.Count == 0)
                    continue;

                foreach (var (path, root) in result.Rewrites)
                    byPath[path].Replace(root);

                if (index + 1 < _scenarios.Count)
                    current = Recompile(current, result.Rewrites, v8Project);
            }
        });
    }

    // Later scenarios see the trees rewritten by earlier ones with fresh semantics against the same v8 project.
    private static List<CSharpSource> Recompile(
        List<CSharpSource> current,
        IReadOnlyDictionary<AppPath, CompilationUnitSyntax> rewrites,
        CSharpProject project
    )
    {
        var trees = new SyntaxTree[current.Count];
        for (var i = 0; i < current.Count; i++)
        {
            var file = current[i];
            trees[i] = rewrites.TryGetValue(file.Path, out var updated)
                ? CSharpSyntaxTree.Create(updated, project.ParseOptions, file.Path.Value)
                : file.Root.SyntaxTree;
        }

        var compilation = project.WithoutCode.AddSyntaxTrees(trees.Where((_, i) => project.Compiles(current[i].Path)));
        List<CSharpSource> next = new(current.Count);
        for (var i = 0; i < current.Count; i++)
        {
            var path = current[i].Path;
            var tree = trees[i];
            var root = (CompilationUnitSyntax)tree.GetRoot();
            var semantics = project.Compiles(path) ? compilation.GetSemanticModel(tree) : null;
            next.Add(new CSharpSource(path, root, semantics));
        }

        return next;
    }
}
