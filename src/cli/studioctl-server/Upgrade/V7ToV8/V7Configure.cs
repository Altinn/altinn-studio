using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V7ToV8;

/// <summary>v8 installs the standard middleware in one call.</summary>
internal sealed class V7Configure : IMigration
{
    private const string Common = "app.UseAltinnAppCommonConfiguration();";
    private const string Extensions = "Altinn.App.Api.Extensions";
    public string Id => "csharp.v7Configure";
    public string Name => "Common middleware in Program.cs";

    public void Define(MigrationBuilder migration)
    {
        var program = migration.Edits(V7Code.Program);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(program))
            {
                foreach (var global in file.Root.Members.OfType<GlobalStatementSyntax>())
                {
                    if (
                        global.Statement
                        is not LocalFunctionStatementSyntax
                        {
                            Identifier.ValueText: "Configure",
                            ParameterList.Parameters.Count: 0,
                            Body: { } body
                        } function
                    )
                        continue;
                    var remove = body.Statements.Where(Standard).ToHashSet();
                    var configured = body.Statements.Any(s =>
                        s.ToString() is Common or "_ = app.UseAltinnAppCommonConfiguration();"
                    );
                    if (remove.Count == 0 && (configured || !body.DescendantTokens().Any(t => t.ValueText == "app")))
                        continue;
                    var statements = body.Statements.Where(s => !remove.Contains(s)).ToList();
                    // The blank lines that set a statement apart from the ones removed above it go with them.
                    if (statements.Count > 0 && remove.Contains(body.Statements[0]))
                        statements[0] = statements[0]
                            .WithLeadingTrivia(WithoutBlankLines(statements[0].GetLeadingTrivia()));
                    if (!configured)
                    {
                        var last = body.Statements.LastOrDefault(s => s is ExpressionStatementSyntax);
                        var indent =
                            last?.GetLeadingTrivia().LastOrDefault(t => t.IsKind(SyntaxKind.WhitespaceTrivia))
                            ?? default;
                        var common = SyntaxFactory
                            .ParseStatement(Common)
                            .WithTrailingTrivia(UsingDirectives.NewLine(file.Root));
                        if (last is not null && remove.Contains(last))
                            common = common.WithTrailingTrivia(last.GetTrailingTrivia());
                        if (indent.IsKind(SyntaxKind.WhitespaceTrivia))
                            common = common.WithLeadingTrivia(indent);
                        statements.Insert(
                            statements.LastOrDefault() is ReturnStatementSyntax
                                ? statements.Count - 1
                                : statements.Count,
                            common
                        );
                    }
                    var root = file.Root.ReplaceNode(body, body.WithStatements(SyntaxFactory.List(statements)));
                    if (!configured && !CSharpNames.Of([file.Root]).Imports(body, Extensions))
                        root = UsingDirectives.Add(root, Extensions);
                    file.Replace(root);
                    run.Report(
                        Finding.Changed(
                            "csharp.commonConfiguration",
                            $"Replaced the standard middleware in {file.Path} with {Common}",
                            [V7Code.At(file, function.ParameterList)]
                        )
                    );
                    break;
                }
            }
        });
    }

    private static SyntaxTriviaList WithoutBlankLines(SyntaxTriviaList trivia)
    {
        int start = 0;
        for (int i = 0; i < trivia.Count; i++)
        {
            if (trivia[i].IsKind(SyntaxKind.EndOfLineTrivia))
                start = i + 1;
            else if (!trivia[i].IsKind(SyntaxKind.WhitespaceTrivia))
                break;
        }

        return SyntaxFactory.TriviaList(trivia.Skip(start));
    }

    private static bool Standard(StatementSyntax statement) =>
        statement switch
        {
            IfStatementSyntax condition => condition.Condition.ToString() == "app.Environment.IsDevelopment()",
            ExpressionStatementSyntax expression => expression.ToString()
                is "app.UseDefaultSecurityHeaders();"
                    or "app.UseRouting();"
                    or "app.UseStaticFiles('/' + applicationId);"
                    or "app.UseAuthentication();"
                    or "app.UseAuthorization();"
                    or "app.UseHealthChecks(\"/health\");"
                || expression.ToString().StartsWith("app.UseEndpoints(endpoints", StringComparison.Ordinal),
            _ => false,
        };
}
