using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// What every file of an app has at hand once the upgrade has run, for a test that compiles what a C# migration
/// wrote: the namespaces the SDK imports with implicit usings on, and the one the upgrade adds as a global using.
/// </summary>
internal static class UpgradedApp
{
    public static List<Diagnostic> Errors(
        UpgradeRun run,
        CSharpCompilation compilation,
        IEnumerable<string> paths,
        CSharpParseOptions? options = null
    )
    {
        var token = TestContext.Current.CancellationToken;
        var trees = paths.Select(path =>
            CSharpSyntaxTree.ParseText(run.Text(path), options, path, cancellationToken: token)
        );
        return
        [
            .. Compile(compilation, trees).GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error),
        ];
    }

    public static void AssertCompiles(
        UpgradeRun run,
        CSharpCompilation compilation,
        IEnumerable<string> paths,
        CSharpParseOptions? options = null
    )
    {
        var errors = Errors(run, compilation, paths, options);
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    /// <summary>The compilation with code added, and with those namespaces at hand as far as it has them.</summary>
    public static CSharpCompilation Compile(CSharpCompilation compilation, IEnumerable<SyntaxTree> code)
    {
        List<SyntaxTree> trees = [.. code];
        var usings = CSharpSyntaxTree.ParseText(
            string.Concat(
                TypeNames
                    .AtHandAfterTheUpgrade.Where(name => Has(compilation, name))
                    .Order(StringComparer.Ordinal)
                    .Select(name => $"global using {name};\n")
            ),
            // Every file of a compilation is parsed for the same version of the language.
            trees is [var first, ..]
                ? first.Options as CSharpParseOptions
                : null,
            "GlobalUsings.g.cs",
            cancellationToken: TestContext.Current.CancellationToken
        );
        return compilation.AddSyntaxTrees(trees.Prepend(usings));
    }

    private static bool Has(CSharpCompilation compilation, string @namespace)
    {
        INamespaceSymbol? found = compilation.GlobalNamespace;
        foreach (var part in @namespace.Split('.'))
            found = found?.GetNamespaceMembers().FirstOrDefault(member => member.Name == part);
        return found is not null;
    }
}
