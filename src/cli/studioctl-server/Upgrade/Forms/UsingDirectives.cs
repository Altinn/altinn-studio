using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

internal static class UsingDirectives
{
    public static UsingDirectiveSyntax Create(string ns, SyntaxTrivia endOfLine) =>
        SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(ns)).NormalizeWhitespace().WithTrailingTrivia(endOfLine);

    public static SyntaxTrivia NewLine(SyntaxNode node) =>
        node.DescendantTrivia().FirstOrDefault(t => t.IsKind(SyntaxKind.EndOfLineTrivia)) is { RawKind: not 0 } line
            ? line
            : SyntaxFactory.LineFeed;

    // A directive goes with its line. A comment or a preprocessor directive on the lines above it stays, and so does a
    // comment after it on its line, without the spaces before it. They go one at a time, so that what one leaves goes
    // before the next, with the blank lines between them.
    public static CompilationUnitSyntax RemoveTracked(
        CompilationUnitSyntax tracked,
        IEnumerable<UsingDirectiveSyntax> directives
    )
    {
        foreach (var directive in directives)
        {
            var current = tracked.GetCurrentNode(directive) ?? throw new InvalidOperationException("Not tracked.");
            var leading = current.GetLeadingTrivia();
            var trailing = current.GetTrailingTrivia();
            var kept = current
                .WithLeadingTrivia(leading.All(IsBlank) ? default : leading)
                .WithTrailingTrivia(
                    trailing.Any(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                        ? trailing.Where(trivia => !trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                        : default
                );
            tracked = tracked.ReplaceNode(current, kept);
            tracked =
                tracked.RemoveNode(
                    tracked.GetCurrentNode(directive) ?? throw new InvalidOperationException("Not tracked."),
                    SyntaxRemoveOptions.KeepExteriorTrivia
                ) ?? throw new InvalidOperationException("A compilation unit stays when its using directives go.");
        }
        return tracked;
    }

    public static bool IsBlank(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);
}
