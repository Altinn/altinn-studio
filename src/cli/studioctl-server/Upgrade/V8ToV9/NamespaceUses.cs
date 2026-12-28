using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Whether the code of a file uses a namespace, as the compiler says. A migration removes a using directive of a
/// namespace v9 no longer brings only where the compiler says that nothing else in the file uses it.
/// </summary>
internal static class NamespaceUses
{
    /// <summary>
    /// Whether anything in the file but its using directives may use a symbol that <paramref name="isIn"/> says is
    /// in the namespace, by the name of its assembly or of its namespace. Without the compiler's word that it does
    /// not, it may: when the file has no semantics, does not compile, or has code a preprocessor condition leaves out.
    /// </summary>
    public static bool MayUse(CSharpSource file, Func<string, bool> isIn)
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
            .Any(symbol => IsIn(symbol, isIn));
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

    // Whether a symbol is declared in the namespace: in an assembly of it, or in a namespace of it.
    private static bool IsIn(ISymbol symbol, Func<string, bool> isIn)
    {
        var declared = symbol is IMethodSymbol { ReducedFrom: { } extension } ? extension : symbol.OriginalDefinition;
        if (declared.ContainingAssembly?.Name is { } assembly && isIn(assembly))
            return true;
        var @namespace = declared as INamespaceSymbol ?? declared.ContainingNamespace;
        return @namespace is not null && isIn(@namespace.ToDisplayString());
    }
}
