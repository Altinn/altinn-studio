using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

/// <summary>v8 compares the data itself, so processors no longer return whether the data changed.</summary>
internal sealed class V7DataProcessor : IMigration
{
    private const string Processor = "Altinn.App.Core.Features.IDataProcessor";
    public string Id => "csharp.v7DataProcessor";
    public string Name => "Data processor signatures";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V7Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
            {
                var edits = new Dictionary<MethodDeclarationSyntax, MethodDeclarationSyntax>();
                foreach (var method in file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (
                        method.Identifier.ValueText is not ("ProcessDataWrite" or "ProcessDataRead")
                        || method.ParameterList.Parameters.Count != 3
                        || (method.ReturnType is QualifiedNameSyntax qualified ? qualified.Right : method.ReturnType)
                            is not GenericNameSyntax
                            {
                                Identifier.ValueText: "Task",
                                TypeArgumentList.Arguments: [
                                    PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.BoolKeyword },
                                ]
                            } task
                        || (
                            file.Semantics is null
                            && method.ParameterList.Parameters[0].Type?.GetLastToken().ValueText != "Instance"
                        )
                        || !V7Feature.Implements(method, Processor, file.Semantics, names)
                    )
                        continue;

                    var result = method.ReturnType.ReplaceNode(
                        task,
                        SyntaxFactory.IdentifierName(task.Identifier).WithTriviaFrom(task)
                    );
                    var updated = WithoutResult(method).WithReturnType(result);
                    if (method.Identifier.ValueText == "ProcessDataWrite")
                        updated = V7Feature.Append(updated, SyntaxFactory.ParseTypeName("object?"), "previousData");
                    edits[method] = V7Feature.Append(updated, SyntaxFactory.ParseTypeName("string?"), "language");
                    run.Report(
                        Finding.Changed(
                            "csharp.dataProcessor",
                            $"Updated {method.Identifier.ValueText} in {file.Path} to return Task and take the parameters required by v8.",
                            [V7Code.At(file, method.ParameterList)]
                        )
                    );
                }
                if (edits.Count > 0)
                    file.Replace(file.Root.ReplaceNodes(edits.Keys, (before, _) => edits[before]));
            }
        });
    }

    private static MethodDeclarationSyntax WithoutResult(MethodDeclarationSyntax method)
    {
        var asynchronous = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
        if (method.ExpressionBody is { } arrow && asynchronous)
            return method
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(
                    SyntaxFactory
                        .Block(Exit(arrow.Expression))
                        .NormalizeWhitespace()
                        .WithTriviaFrom(arrow)
                        .WithTrailingTrivia(method.GetTrailingTrivia())
                );
        if (method.Body is not { } body)
            return method;

        // Returns in a lambda or local function still have the return type of that function.
        var returns = body.DescendantNodes(node =>
                node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            )
            .OfType<ReturnStatementSyntax>();
        return method.ReplaceNodes(
            returns,
            (original, _) =>
            {
                if (original.Expression is not { } expression)
                    return original;
                if (asynchronous)
                    return Exit(expression).WithTriviaFrom(original);

                // Task<bool> is a Task. Returning it preserves exceptions, side effects and completion.
                return SimpleResult(expression)
                    ? original.WithExpression(
                        SyntaxFactory.ParseExpression("Task.CompletedTask").WithTriviaFrom(expression)
                    )
                    : original;
            }
        );
    }

    private static bool SimpleResult(ExpressionSyntax expression) =>
        expression
            is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.ValueText: "Task" },
                    Name.Identifier.ValueText: "FromResult"
                },
                ArgumentList.Arguments: [{ Expression: LiteralExpressionSyntax or IdentifierNameSyntax }]
            };

    private static StatementSyntax Exit(ExpressionSyntax value)
    {
        if (
            value is LiteralExpressionSyntax or IdentifierNameSyntax
            || value is AwaitExpressionSyntax awaited && SimpleResult(awaited.Expression)
        )
            return SyntaxFactory.ReturnStatement();
        // A return can be the single statement of an if. Keep evaluation and exit together.
        var evaluate = value is AwaitExpressionSyntax or InvocationExpressionSyntax
            ? value
            : SyntaxFactory.AssignmentExpression(
                SyntaxKind.SimpleAssignmentExpression,
                SyntaxFactory.IdentifierName("_"),
                value
            );
        return SyntaxFactory
            .Block(SyntaxFactory.ExpressionStatement(evaluate), SyntaxFactory.ReturnStatement())
            .NormalizeWhitespace();
    }
}
