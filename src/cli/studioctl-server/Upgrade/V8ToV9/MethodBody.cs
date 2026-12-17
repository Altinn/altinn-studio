using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal static class MethodBody
{
    public static MethodDeclarationSyntax Prepend(
        MethodDeclarationSyntax method,
        IReadOnlyList<StatementSyntax> locals,
        string lineEnding
    )
    {
        if (method.Body is { } body)
        {
            var indentation =
                body.Statements.Count == 0
                    ? SyntaxFactory.Whitespace(Inner(method))
                    : body.Statements[0]
                        .GetLeadingTrivia()
                        .LastOrDefault(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia));
            bool ownLine =
                body.OpenBraceToken.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia)
                || body.Statements.Count > 0 && body.Statements[0].GetLeadingTrivia().Any(SyntaxKind.EndOfLineTrivia);
            var statements = locals.Select(local =>
                local
                    .WithLeadingTrivia(
                        indentation == default ? SyntaxFactory.TriviaList() : SyntaxFactory.TriviaList(indentation)
                    )
                    .WithTrailingTrivia(
                        ownLine
                            ? SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(lineEnding))
                            : SyntaxFactory.TriviaList()
                    )
            );
            return method.WithBody(body.WithStatements(body.Statements.InsertRange(0, statements)));
        }
        if (method.ExpressionBody is not { } arrow)
            return method;

        var semicolon = SyntaxFactory.Token(SyntaxKind.SemicolonToken);
        StatementSyntax result = arrow.Expression is ThrowExpressionSyntax thrown
            ? SyntaxFactory.ThrowStatement(
                SyntaxFactory.Token(SyntaxKind.ThrowKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                thrown.Expression.WithoutLeadingTrivia(),
                semicolon
            )
            : SyntaxFactory.ReturnStatement(
                SyntaxFactory.Token(SyntaxKind.ReturnKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                arrow.Expression.WithoutLeadingTrivia(),
                semicolon
            );
        return Block(method, [.. locals, result], lineEnding);
    }

    public static string Inner(MethodDeclarationSyntax method) =>
        Indentation(method) + (Indentation(method).Contains('\t', StringComparison.Ordinal) ? "\t" : "    ");

    public static MethodDeclarationSyntax Block(
        MethodDeclarationSyntax method,
        IReadOnlyList<StatementSyntax> statements,
        string lineEnding
    )
    {
        var arrow = method.ExpressionBody ?? throw new InvalidOperationException();
        var outer = Indentation(method);
        var inner = Inner(method);
        var block = SyntaxFactory.Block(
            SyntaxFactory.Token(
                [SyntaxFactory.EndOfLine(lineEnding), SyntaxFactory.Whitespace(outer)],
                SyntaxKind.OpenBraceToken,
                [SyntaxFactory.EndOfLine(lineEnding)]
            ),
            SyntaxFactory.List(
                statements.Select(statement =>
                    statement
                        .WithLeadingTrivia(SyntaxFactory.Whitespace(inner))
                        .WithTrailingTrivia(SyntaxFactory.EndOfLine(lineEnding))
                )
            ),
            SyntaxFactory.Token(
                [SyntaxFactory.Whitespace(outer)],
                SyntaxKind.CloseBraceToken,
                method.SemicolonToken.TrailingTrivia
            )
        );

        // The block starts on a line of its own, so what separated the parameters from the arrow goes.
        var beforeArrow = arrow.ArrowToken.GetPreviousToken();
        var trimmed = method.ReplaceToken(
            beforeArrow,
            beforeArrow.WithTrailingTrivia(
                beforeArrow
                    .TrailingTrivia.Reverse()
                    .SkipWhile(trivia =>
                        trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia)
                    )
                    .Reverse()
            )
        );
        return trimmed.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block);
    }

    // The whitespace the line of the method starts with.
    public static string Indentation(MethodDeclarationSyntax method) =>
        method
            .GetLeadingTrivia()
            .Reverse()
            .TakeWhile(trivia => !trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            .LastOrDefault(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            .ToString();

    // The line ending of the file, so that a line put in ends as the lines around it.
    public static string LineEnding(CompilationUnitSyntax root) =>
        root.DescendantTrivia().FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia)).ToString()
            is { Length: > 0 } ending
            ? ending
            : "\n";
}
