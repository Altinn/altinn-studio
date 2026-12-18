using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the <c>using</c> directives of the Application Insights SDK, <c>Microsoft.ApplicationInsights</c> and the
/// namespaces in it, from a file that uses nothing of the SDK. v8 brought the SDK to the app through
/// <c>Altinn.App.Api</c> and v9 does not, so such a directive, often one an IDE left, keeps the app from compiling.
/// </summary>
/// <remarks>
/// Only the compiler tells that nothing in a file uses the SDK, so without the project nothing is removed. Nor is
/// anything in a file that does not compile in v8, or that has code a preprocessor condition leaves out, which the
/// compiler does not see. The file is read as it was before the upgrade, since the migrations before this one have
/// moved names in it to v9, where v8 does not find them, and none of them adds a use of the SDK. An alias and a global
/// using stay too: they name the SDK for code elsewhere. <see cref="RemovedApis"/> reports the directives that stay.
/// </remarks>
internal sealed class UnusedApplicationInsightsUsings : IMigration
{
    private const string Sdk = "Microsoft.ApplicationInsights";

    public string Id => "csharp.unusedApplicationInsightsUsings";
    public string Name => "Unused Application Insights usings";
    public string CleanMessage => "No unused using directives of the Application Insights SDK";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        var source = migration.ReadsSource(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            if (!files.Any(file => SdkUsings(file.Root).Any()))
                return;

            var before = run.Read(source).ToDictionary(file => file.Path);
            foreach (var file in files)
            {
                var directives = SdkUsings(file.Root).ToList();
                if (directives.Count == 0 || !before.TryGetValue(file.Path, out var original) || UsesSdk(original))
                    continue;

                run.Report(
                    Finding.Changed(
                        "v9.csharp.unusedApplicationInsightsUsings",
                        $"Removed the using directive(s) of the Application Insights SDK in {file.Path}: nothing in the file uses the SDK, which v9 no longer brings in.",
                        [
                            .. directives.Select(directive =>
                                CSharpFile.At(file.Path, directive, $"using {directive.NamespaceOrType}")
                            ),
                        ]
                    )
                );
                file.Replace(
                    RedundantUsings.WithoutBlankLinesAtTheTop(
                        UsingDirectives.RemoveTracked(file.Root.TrackNodes(directives), directives)
                    )
                );
            }
        });
    }

    // The directives that import the SDK, or a type of it with using static, and that only this file reads.
    private static IEnumerable<UsingDirectiveSyntax> SdkUsings(CompilationUnitSyntax root) =>
        !CSharpFileIndex.Of(root).HasNamespaceTokens(Sdk)
            ? []
            : root.DescendantNodes()
                .OfType<UsingDirectiveSyntax>()
                .Where(directive =>
                    directive.Alias is null
                    && directive.GlobalKeyword.IsKind(SyntaxKind.None)
                    && directive.Name is { } name
                    && IsSdk(Written(name))
                );

    // Whether anything in the file but its using directives may use the SDK. Without the compiler's word that it
    // does not, it may.
    private static bool UsesSdk(CSharpSource file)
    {
        if (
            file.Semantics is not { } semantics
            || semantics.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            || CSharpFileIndex.Of(file.Root).HasDisabledText
        )
            return true;

        return file
            .Root.DescendantNodes(node => node is not UsingDirectiveSyntax)
            .Where(node => node is not UsingDirectiveSyntax)
            .SelectMany(node => Bound(semantics, node))
            .Any(IsSdk);
    }

    // What a node refers to, also what it calls without naming it, such as an extension Add of a collection
    // initializer, GetEnumerator or GetAwaiter, which a using directive can bring in as well.
    private static IEnumerable<ISymbol> Bound(SemanticModel semantics, SyntaxNode node)
    {
        IEnumerable<ISymbol?> symbols = node switch
        {
            SimpleNameSyntax or AttributeSyntax or QueryClauseSyntax or OrderingSyntax or SelectOrGroupClauseSyntax =>
                Symbols(semantics.GetSymbolInfo(node)),
            CommonForEachStatementSyntax loop => ForEach(semantics.GetForEachStatementInfo(loop)),
            AwaitExpressionSyntax awaited => [semantics.GetAwaitExpressionInfo(awaited).GetAwaiterMethod],
            ExpressionSyntax element
                when node.Parent is InitializerExpressionSyntax initializer
                    && initializer.IsKind(SyntaxKind.CollectionInitializerExpression) => Symbols(
                semantics.GetCollectionInitializerSymbolInfo(element)
            ),
            _ => [],
        };
        return symbols.OfType<ISymbol>();
    }

    private static IEnumerable<ISymbol?> Symbols(SymbolInfo info) => [info.Symbol, .. info.CandidateSymbols];

    private static IEnumerable<ISymbol?> ForEach(ForEachStatementInfo info) =>
        [info.GetEnumeratorMethod, info.MoveNextMethod, info.CurrentProperty];

    // Whether a symbol is declared by the SDK: in an assembly of it, or in a namespace of it.
    private static bool IsSdk(ISymbol symbol)
    {
        var declared = symbol is IMethodSymbol { ReducedFrom: { } extension } ? extension : symbol.OriginalDefinition;
        if (declared.ContainingAssembly?.Name is { } assembly && IsSdk(assembly))
            return true;
        var @namespace = declared as INamespaceSymbol ?? declared.ContainingNamespace;
        return @namespace is not null && IsSdk(@namespace.ToDisplayString());
    }

    private static bool IsSdk(string name) => name == Sdk || name.StartsWith(Sdk + ".", StringComparison.Ordinal);

    // The name without spaces, and without global:: in front, which names the same namespace.
    private static string Written(NameSyntax name)
    {
        var written = string.Concat(name.WithoutTrivia().ToString().Where(c => !char.IsWhiteSpace(c)));
        return written.StartsWith("global::", StringComparison.Ordinal) ? written["global::".Length..] : written;
    }
}
