using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.Forms;

internal static class UsingDirectives
{
    // The orders a person keeps using directives in: by name character by character, or part by part ignoring case as
    // an IDE sorts them, and either with the System namespaces first.
    private static readonly IComparer<string>[] _orders =
    [
        StringComparer.Ordinal,
        SystemFirst(StringComparer.Ordinal),
        Comparer<string>.Create(ByParts),
        SystemFirst(Comparer<string>.Create(ByParts)),
    ];

    private static IComparer<string> SystemFirst(IComparer<string> byName) =>
        Comparer<string>.Create(
            (left, right) =>
                (IsSystem(right).CompareTo(IsSystem(left)) is var system and not 0)
                    ? system
                    : byName.Compare(left, right)
        );

    private static int ByParts(string left, string right)
    {
        var lefts = left.Split('.');
        var rights = right.Split('.');
        for (int i = 0; i < Math.Min(lefts.Length, rights.Length); i++)
        {
            int part = StringComparer.OrdinalIgnoreCase.Compare(lefts[i], rights[i]) is var ignoringCase and not 0
                ? ignoringCase
                : StringComparer.Ordinal.Compare(lefts[i], rights[i]);
            if (part != 0)
                return part;
        }
        return lefts.Length.CompareTo(rights.Length);
    }

    private static bool IsSystem(string ns) => ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal);

    // How many parts from the start two namespaces have in common.
    private static int Shared(string left, string right) =>
        left.Split('.').Zip(right.Split('.')).TakeWhile(parts => parts.First == parts.Second).Count();

    public static UsingDirectiveSyntax Create(string ns, SyntaxTrivia endOfLine) =>
        SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(ns)).NormalizeWhitespace().WithTrailingTrivia(endOfLine);

    /// <summary>
    /// Adds a using directive for a namespace to the file, unless it has one. It goes where a person would put it: in
    /// order among the plain using directives when they are in order, and otherwise among those that share the most of
    /// the namespace with it, in their order when they have one and after the last of them when they have none. With
    /// no directive to put it among, it goes after the last one, and in a file without any, first.
    /// </summary>
    public static CompilationUnitSyntax Add(CompilationUnitSyntax root, string ns)
    {
        var plain = root
            .Usings.Where(u =>
                u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.GlobalKeyword.IsKind(SyntaxKind.None)
            )
            .ToList();
        if (plain.Any(u => Name(u) == ns))
            return root;
        var endOfLine = NewLine(root);
        var directive = Create(ns, endOfLine);
        if (root.Usings.Count == 0)
        {
            // What heads the file, such as a comment or a #define, which must be first, stays above it, and a blank line
            // follows it.
            var first = root.GetFirstToken(includeZeroWidth: true);
            return root.ReplaceToken(first, first.WithLeadingTrivia(endOfLine))
                .WithUsings([directive.WithLeadingTrivia(first.LeadingTrivia)]);
        }
        var among = OrderOf(plain) is not null ? plain : Relatives(plain, ns);
        if (among.Count == 0)
            return root.AddUsings(directive);
        var order = OrderOf(among);
        if (order is null)
            return root.InsertNodesAfter(among[^1], [directive]);

        var next = among.FirstOrDefault(u => order.Compare(Name(u), ns) > 0);
        var previous = among.LastOrDefault(u => order.Compare(Name(u), ns) < 0);
        // Between two groups of directives, it goes with the one that has more of the namespace in common.
        if (next is null || previous is not null && Shared(Name(previous), ns) >= Shared(Name(next), ns))
            return root.InsertNodesAfter(previous ?? among[^1], [directive]);
        // What is above the next directive, such as a comment at the top of the file or a blank line before a group,
        // stays above.
        return root.ReplaceNode(
            next,
            [directive.WithLeadingTrivia(next.GetLeadingTrivia()), next.WithLeadingTrivia(default(SyntaxTriviaList))]
        );
    }

    /// <summary>Adds using directives for the namespaces given, as <see cref="Add(CompilationUnitSyntax, string)"/> does.</summary>
    public static CompilationUnitSyntax Add(CompilationUnitSyntax root, IEnumerable<string?> namespaces)
    {
        foreach (var ns in namespaces.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            root = Add(root, ns);
        return root;
    }

    private static string Name(UsingDirectiveSyntax directive) => directive.NamespaceOrType.ToString();

    private static IComparer<string>? OrderOf(List<UsingDirectiveSyntax> directives)
    {
        var names = directives.Select(Name).ToList();
        return _orders.FirstOrDefault(order => names.SequenceEqual(names.Order(order)));
    }

    // The directives with the most of the namespace in common with it, from at least its first part.
    private static List<UsingDirectiveSyntax> Relatives(List<UsingDirectiveSyntax> directives, string ns)
    {
        int most = directives.Select(u => Shared(Name(u), ns)).DefaultIfEmpty().Max();
        return most == 0 ? [] : directives.Where(u => Shared(Name(u), ns) == most).ToList();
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
