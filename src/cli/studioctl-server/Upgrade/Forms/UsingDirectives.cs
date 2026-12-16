using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

internal static class UsingDirectives
{
    private static readonly IComparer<string> _byName = StringComparer.Ordinal;
    private static readonly IComparer<string> _systemFirst = Comparer<string>.Create(
        (left, right) =>
            (IsSystem(right).CompareTo(IsSystem(left)) is var system and not 0)
                ? system
                : StringComparer.Ordinal.Compare(left, right)
    );

    private static bool IsSystem(string ns) => ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal);

    public static UsingDirectiveSyntax Create(string ns, SyntaxTrivia endOfLine) =>
        SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(ns)).NormalizeWhitespace().WithTrailingTrivia(endOfLine);

    /// <summary>
    /// Adds a using directive for a namespace to the file. It goes in order among the plain using directives when they
    /// are in order, as a person would put it, and after the last one when they are not.
    /// </summary>
    public static CompilationUnitSyntax Add(CompilationUnitSyntax root, string ns)
    {
        var directive = Create(ns, NewLine(root));
        var plain = root
            .Usings.Where(u =>
                u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.GlobalKeyword.IsKind(SyntaxKind.None)
            )
            .ToList();
        var names = plain.Select(u => u.NamespaceOrType.ToString()).ToList();
        // Directives are in order either by name, or by name with the System namespaces first.
        var order = new[] { _byName, _systemFirst }.FirstOrDefault(order => names.SequenceEqual(names.Order(order)));
        if (plain.Count == 0 || order is null)
            return root.AddUsings(directive);

        var next = plain.FirstOrDefault(u => order.Compare(u.NamespaceOrType.ToString(), ns) > 0);
        if (next is null)
            return root.InsertNodesAfter(plain[^1], [directive]);

        // What is above the first directive, such as a comment at the top of the file, stays at the top.
        if (next == root.Usings[0])
            return root.ReplaceNode(
                next,
                [
                    directive.WithLeadingTrivia(next.GetLeadingTrivia()),
                    next.WithLeadingTrivia(default(SyntaxTriviaList)),
                ]
            );
        return root.InsertNodesBefore(next, [directive]);
    }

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
