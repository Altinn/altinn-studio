using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

internal sealed class CompiledFiles(IReadOnlyList<CSharpFile> files)
{
    private readonly Dictionary<SyntaxTree, CSharpFile> _byTree = files.ToDictionary(file => file.Root.SyntaxTree);
    public IEnumerable<(CSharpFile File, SemanticModel Semantics)> Compiled =>
        from file in _byTree.Values
        where file.Semantics is not null
        select (file, file.Semantics);

    public (CSharpFile File, MethodDeclarationSyntax Method)? Method(IMethodSymbol method)
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
            if (
                _byTree.TryGetValue(reference.SyntaxTree, out var file)
                && file.Root.FindNode(reference.Span) is MethodDeclarationSyntax declaration
            )
                return (file, declaration);
        return null;
    }

    public IEnumerable<(CSharpFile File, T Node)> Declarations<T>(ISymbol symbol)
        where T : SyntaxNode
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
            if (
                _byTree.TryGetValue(reference.SyntaxTree, out var file)
                && file.Semantics is not null
                && reference.GetSyntax() is T declaration
            )
                yield return (file, declaration);
    }
}
