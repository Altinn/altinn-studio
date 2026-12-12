using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Removes the <c>RowRemovalOption</c> argument v9 dropped from <c>LayoutEvaluator.RemoveHiddenData</c>,
/// <c>IInstanceDataAccessor.GetCleanAccessor</c>, <c>LayoutEvaluatorState.RemoveDataField</c> and
/// <c>IFormDataWrapper.RemoveField</c>. v9 always deletes hidden rows.
/// </summary>
/// <remarks>
/// <p>Runs after <see cref="AsyncSuffixApiMigration"/>, which renames <c>RemoveHiddenDataAsync</c> and adds
/// <c>evaluateRemoveWhenHidden: false</c> to its two-argument calls while the option is still there. A synchronous
/// two-argument <c>RemoveHiddenData</c> call it could not await is left for that step's report.</p>
/// <p>An argument is only removed when the semantic model binds the call to the SDK and types the argument as the
/// SDK's <c>RowRemovalOption</c>. <c>DeleteRow</c> does what v9 does. Other values, and <c>GetCleanAccessor()</c>
/// without an argument, which defaulted to <c>SetToNull</c>, kept hidden rows, so the rows after them now get a lower
/// index: those calls are reported for the developer to check. Without a semantic model nothing is rewritten, since an
/// app method or enum of the same name cannot be told apart, and the calls that look like they pass the option are
/// reported. Every other reference to <c>RowRemovalOption</c> is reported, since it no longer compiles against v9.</p>
/// </remarks>
internal sealed class RowRemovalOptionMigration
{
    private const string TypeName = "RowRemovalOption";
    private const string TypeNamespace = "Altinn.App.Core.Helpers";
    private const string ParameterName = "rowRemovalOption";
    private const string DeleteRow = "DeleteRow";
    private const string GetCleanAccessor = "GetCleanAccessor";
    private const string RemoveHiddenData = "RemoveHiddenData";

    private const string RowsKeptAdvice =
        "v9 deletes hidden repeating group rows instead of keeping them, so the rows after a hidden row get a lower "
        + "index. Check code that uses row indexes from this data; ToOriginalField on the clean accessor finds the "
        + "same field in the original data.";

    private static readonly HashSet<string> _methods = new(StringComparer.Ordinal)
    {
        RemoveHiddenData,
        "RemoveHiddenDataAsync",
        GetCleanAccessor,
        "RemoveDataField",
        "RemoveField",
    };

    private readonly CSharpSourceScanner _scanner;

    public RowRemovalOptionMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate()
    {
        var rewrites = new List<string>();
        var rowsKept = new List<string>();
        var unverified = new List<string>();
        var remaining = new List<string>();

        // Snapshot: Update replaces list entries, which would invalidate a live enumerator.
        foreach (var file in _scanner.Files.ToArray())
        {
            var semanticModel = file.SemanticModel;
            var removed = new List<ArgumentSyntax>();
            var reported = new HashSet<SyntaxNode>();
            foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (CSharpSemanticQueries.InvokedName(invocation)?.Identifier.ValueText is not { } name)
                {
                    continue;
                }
                if (!_methods.Contains(name))
                {
                    continue;
                }

                var location = $"{file.RelativePath}:{file.GetLine(invocation)}";
                if (semanticModel is null)
                {
                    if (invocation.ArgumentList.Arguments.Any(LooksLikeRowRemovalOption))
                    {
                        unverified.Add($"{location}: {Describe(invocation)}");
                        reported.Add(Statement(invocation));
                    }
                    continue;
                }

                // A synchronous call the Async suffix step could not await, which that step reports
                if (name == RemoveHiddenData && invocation.ArgumentList.Arguments.Count == 2)
                {
                    continue;
                }

                var method = BoundMethod(invocation, semanticModel);
                if (method is not null && !CSharpSemanticQueries.IsAltinnAppSymbol(method))
                {
                    continue;
                }

                if (
                    name == GetCleanAccessor
                    && invocation.ArgumentList.Arguments.Count == 0
                    && method?.Parameters.Any(parameter => IsSdkRowRemovalOption(parameter.Type)) == true
                )
                {
                    rowsKept.Add($"{location}: {GetCleanAccessor}() kept hidden rows as null in v8");
                    continue;
                }

                foreach (var argument in invocation.ArgumentList.Arguments)
                {
                    if (!IsSdkRowRemovalOption(semanticModel.GetTypeInfo(argument.Expression).Type))
                    {
                        continue;
                    }

                    removed.Add(argument);
                    var rewrite = $"{location}: removed {argument.Expression} from {name}";
                    if (IsDeleteRow(argument, semanticModel))
                    {
                        rewrites.Add(rewrite);
                    }
                    else
                    {
                        rowsKept.Add(rewrite);
                    }
                }
            }

            var current = file;
            if (removed.Count > 0)
            {
                var updated = file.Root.ReplaceNodes(
                    removed.Select(argument => argument.Parent).OfType<ArgumentListSyntax>().Distinct(),
                    (original, rewritten) => WithoutArguments(original, rewritten, removed)
                );
                current = _scanner.Update(file, updated);
            }

            foreach (var reference in References(current.Root))
            {
                if (!reported.Contains(reference))
                {
                    remaining.Add($"{current.RelativePath}:{current.GetLine(reference)}: {Describe(reference)}");
                }
            }
        }

        var messages = new List<UpgradeMessage>();
        if (rewrites.Count > 0)
        {
            messages.Warn(
                "v9 always deletes hidden repeating group rows, as RowRemovalOption.DeleteRow did. Removed the argument:"
            );
            messages.WarnRange(rewrites);
        }

        foreach (var location in rowsKept)
        {
            messages.Todo($"{location} - {RowsKeptAdvice}");
        }

        foreach (var location in unverified)
        {
            messages.Todo(
                $"{location} - if this calls the SDK, remove the RowRemovalOption argument, which v9 removed. If it "
                    + $"passed anything but RowRemovalOption.DeleteRow: {RowsKeptAdvice}"
            );
        }

        foreach (var location in remaining)
        {
            messages.Todo(
                $"{location} - RowRemovalOption was removed in v9, which always deletes hidden repeating group "
                    + "rows. Remove the use."
            );
        }

        return new MigrationResult(messages);
    }

    private static IMethodSymbol? BoundMethod(InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        var info = semanticModel.GetSymbolInfo(invocation);
        return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) as IMethodSymbol;
    }

    private static bool IsSdkRowRemovalOption(ITypeSymbol? type) =>
        type is { TypeKind: not TypeKind.Error, Name: TypeName }
        && type.ContainingNamespace?.ToDisplayString() == TypeNamespace
        && CSharpSemanticQueries.IsAltinnAppSymbol(type);

    private static bool IsDeleteRow(ArgumentSyntax argument, SemanticModel semanticModel) =>
        semanticModel.GetSymbolInfo(argument.Expression).Symbol is IFieldSymbol { Name: DeleteRow } field
        && IsSdkRowRemovalOption(field.ContainingType);

    /// <summary>
    /// Without a semantic model: an argument named <c>rowRemovalOption:</c> or one that reads a <c>RowRemovalOption</c>
    /// member, which may be the app's own.
    /// </summary>
    private static bool LooksLikeRowRemovalOption(ArgumentSyntax argument) =>
        argument.NameColon?.Name.Identifier.ValueText == ParameterName
        || argument.Expression is MemberAccessExpressionSyntax { Expression: var receiver }
            && TrailingName(receiver) == TypeName;

    /// <summary>
    /// <paramref name="rewritten"/> without the arguments in <paramref name="removed"/>, matched by position in
    /// <paramref name="original"/>, since <c>ReplaceNodes</c> hands over a copy. Comments around a removed argument
    /// are kept, on the next argument or before the closing parenthesis.
    /// </summary>
    private static ArgumentListSyntax WithoutArguments(
        ArgumentListSyntax original,
        ArgumentListSyntax rewritten,
        List<ArgumentSyntax> removed
    )
    {
        var arguments = rewritten.Arguments;
        var closeParen = rewritten.CloseParenToken;
        for (var index = original.Arguments.Count - 1; index >= 0; index--)
        {
            if (!removed.Contains(original.Arguments[index]))
            {
                continue;
            }

            var comments = Comments(arguments, index);
            var isLast = index == arguments.Count - 1;

            // Removing the last argument also removes the comma before it. Keep the line break after that comma, so
            // that the closing parenthesis of a one-argument-per-line call stays on its own line.
            var lineBreak =
                isLast && index > 0
                    ? arguments
                        .GetSeparator(index - 1)
                        .TrailingTrivia.Where(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                        .ToList()
                    : [];
            arguments = arguments.RemoveAt(index);
            if (lineBreak.Count > 0)
            {
                var last = arguments[^1];
                arguments = arguments.Replace(
                    last,
                    last.WithTrailingTrivia(last.GetTrailingTrivia().AddRange(lineBreak))
                );
            }

            if (comments.Count == 0)
            {
                continue;
            }

            if (isLast)
            {
                closeParen = closeParen.WithLeadingTrivia(comments.AddRange(closeParen.LeadingTrivia));
            }
            else
            {
                var next = arguments[index];
                arguments = arguments.Replace(next, next.WithLeadingTrivia(comments.AddRange(next.GetLeadingTrivia())));
            }
        }

        return rewritten.WithArguments(arguments).WithCloseParenToken(closeParen);
    }

    /// <summary>
    /// The comments around the argument at <paramref name="index"/>, as trivia to put before the token that follows
    /// it: the lines before the argument, and a comment after it on the same line. Empty when there is no comment.
    /// </summary>
    private static SyntaxTriviaList Comments(SeparatedSyntaxList<ArgumentSyntax> arguments, int index)
    {
        var argument = arguments[index];
        var after =
            index < arguments.SeparatorCount
                ? argument.GetTrailingTrivia().AddRange(arguments.GetSeparator(index).TrailingTrivia)
                : argument.GetTrailingTrivia();
        var leading = argument.GetLeadingTrivia();
        if (!leading.Any(IsComment) && !after.Any(IsComment))
        {
            return [];
        }

        // The lines before the argument, without the indentation of the argument itself
        var result = leading
            .Reverse()
            .SkipWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            .Reverse()
            .ToList();
        var comment = after
            .SkipWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            .TakeWhile(trivia => !trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            .ToList();
        if (comment.Count > 0)
        {
            var lineBreak = after.FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
            if (lineBreak.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                // On a line of its own, indented like the argument was
                result.AddRange(leading.Reverse().TakeWhile(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)));
                result.AddRange(comment);
                result.Add(lineBreak);
            }
            else if (index == arguments.Count - 1)
            {
                result.Add(SyntaxFactory.Space);
                result.AddRange(comment);
            }
            else
            {
                result.AddRange(comment);
                result.Add(SyntaxFactory.Space);
            }
        }

        return SyntaxFactory.TriviaList(result);
    }

    private static bool IsComment(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia);

    private static IEnumerable<SyntaxNode> References(CompilationUnitSyntax root) =>
        root.DescendantNodes()
            .OfType<IdentifierNameSyntax>()
            .Where(identifier => identifier.Identifier.ValueText == TypeName)
            // One report per statement or member, not per mention
            .Select(Statement)
            .Distinct();

    private static SyntaxNode Statement(SyntaxNode node) =>
        node.FirstAncestorOrSelf<StatementSyntax>()
        ?? (SyntaxNode?)node.FirstAncestorOrSelf<MemberDeclarationSyntax>()
        ?? node;

    private static string Describe(SyntaxNode node, int maxLength = 100)
    {
        var text = string.Join(" ", node.ToString().Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= maxLength ? text : text[..maxLength] + "...";
    }

    private static string TrailingName(ExpressionSyntax expression) =>
        expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => expression.ToString(),
        };
}
