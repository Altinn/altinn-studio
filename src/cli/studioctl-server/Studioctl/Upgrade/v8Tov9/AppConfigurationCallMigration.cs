using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// <para>Removes the app's own calls that v9 does in its place, and that would otherwise stop the app:</para>
/// <list type="bullet">
/// <item><c>LoadAppConfig(args)</c>, which v9 no longer has. The libraries set up the app's configuration
/// themselves.</item>
/// <item><c>AddUserSecrets&lt;T&gt;()</c> on the app's configuration, for a <c>T</c> declared in the app. ASP.NET
/// Core already loads the app's user secrets in Development. A second source added after the libraries' would let the
/// secrets override values the runtime owns, and the libraries refuse to start with one.</item>
/// </list>
/// <para>A <c>ConfigureAppConfiguration</c> call, an <c>else</c> or an <c>if</c> left empty by that goes too.</para>
/// </summary>
internal sealed class AppConfigurationCallMigration
{
    private readonly CSharpSourceScanner _scanner;

    public AppConfigurationCallMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate()
    {
        var appTypes = _scanner
            .Files.SelectMany(static file => file.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            .Select(static type => type.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        // Top-level statements in Program.cs declare the app's Program class without naming it.
        if (_scanner.Files.Any(static file => file.Root.Members.OfType<GlobalStatementSyntax>().Any()))
        {
            appTypes.Add("Program");
        }

        var messages = new List<UpgradeMessage>();
        // Update replaces the file instance in the scanner, so iterate over a snapshot of the list.
        foreach (var file in _scanner.Files.ToArray())
        {
            var calls = file
                .Root.DescendantNodes()
                .OfType<ExpressionStatementSyntax>()
                .Where(statement => Reason(statement, appTypes) is not null)
                .ToList();
            if (calls.Count == 0)
                continue;

            foreach (var call in calls)
            {
                messages.Ok(
                    $"Removed `{call.Expression}` from {file.RelativePath}:{file.GetLine(call)}: {Reason(call, appTypes)}"
                );
            }

            _scanner.Update(file, Remove(file.Root, calls));
        }

        return new MigrationResult(messages);
    }

    private static string? Reason(ExpressionStatementSyntax statement, HashSet<string> appTypes) =>
        statement.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }
            ? access.Name switch
            {
                IdentifierNameSyntax { Identifier.ValueText: "LoadAppConfig" } =>
                    "v9 sets up the app's configuration itself.",
                GenericNameSyntax { Identifier.ValueText: "AddUserSecrets", TypeArgumentList.Arguments: [var type] }
                    when appTypes.Contains(LastName(type)) =>
                    "ASP.NET Core already loads the app's user secrets in Development, below the values the runtime "
                        + "owns, and the libraries refuse to start with a second source after theirs.",
                _ => null,
            }
            : null;

    private static string LastName(TypeSyntax type) =>
        type switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => type.ToString(),
        };

    private static CompilationUnitSyntax Remove(CompilationUnitSyntax root, IReadOnlyList<SyntaxNode> statements)
    {
        var removed = statements.Select(EmptiedContainer).Distinct().ToList();
        // A call inside another that goes is removed with it.
        var targets = removed.Where(node => !removed.Any(other => other != node && other.Contains(node))).ToList();
        root = root.TrackNodes(targets);
        foreach (var target in targets)
        {
            var current = root.GetCurrentNode(target) ?? throw new InvalidOperationException("Failed to track a call");
            // A comment above the call stays. The call's line and its indentation go.
            var options = current
                .GetLeadingTrivia()
                .Any(static t =>
                    t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)
                )
                ? SyntaxRemoveOptions.KeepLeadingTrivia
                : SyntaxRemoveOptions.KeepNoTrivia;
            root = root.RemoveNode(current, options) ?? throw new InvalidOperationException("Failed to remove a call");
        }

        return root;
    }

    /// <summary>
    /// The node to remove so that nothing empty is left behind: the statement itself, or the <c>else</c>, <c>if</c>
    /// or <c>ConfigureAppConfiguration</c> call that would have nothing left in it.
    /// </summary>
    private static SyntaxNode EmptiedContainer(SyntaxNode statement)
    {
        SyntaxNode removed = statement;
        SyntaxNode node = statement;
        while (true)
        {
            SyntaxNode? parent = node.Parent;
            if (parent is BlockSyntax block && block.Statements.Count == 1)
            {
                node = block;
                continue;
            }

            if (parent is ElseClauseSyntax elseClause)
                return elseClause;

            if (parent is IfStatementSyntax ifStatement && ifStatement.Statement == node && ifStatement.Else is null)
            {
                node = removed = ifStatement;
                continue;
            }

            if (
                parent is ParenthesizedLambdaExpressionSyntax or SimpleLambdaExpressionSyntax
                && parent.Parent?.Parent?.Parent
                    is InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax
                        {
                            Name.Identifier.ValueText: "ConfigureAppConfiguration"
                        },
                        Parent: ExpressionStatementSyntax configureStatement,
                    }
            )
            {
                node = removed = configureStatement;
                continue;
            }

            // A top-level statement in Program.cs goes with its wrapper.
            return removed.Parent is GlobalStatementSyntax global ? global : removed;
        }
    }
}
