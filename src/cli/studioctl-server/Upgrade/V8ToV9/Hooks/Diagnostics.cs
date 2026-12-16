using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal static partial class Diagnostics
{
    public static bool Catches(SyntaxNode node) =>
        node.Ancestors()
            .TakeWhile(n =>
                n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax)
            )
            .OfType<TryStatementSyntax>()
            .Any(t =>
                t.Block.Span.Contains(node.Span)
                && t.Catches.Count > 0
                && !t.Catches.Any(c =>
                    c.Block.DescendantNodes(n =>
                            n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
                        )
                        .Any(n => n is ThrowStatementSyntax or ThrowExpressionSyntax or ReturnStatementSyntax)
                )
            );

    public static void Check(
        Transition graph,
        IReadOnlyDictionary<IMethodSymbol, MethodPlan> plans,
        Changes changes,
        Bindings bindings
    )
    {
        OtherEntries(graph, plans, changes);
        foreach (var plan in plans.Values)
        {
            Saves(plan, graph, plans);
            FormSaves.Check(plan, plans, bindings);
            if (
                plan.Routes.FirstOrDefault(r => r.Start.Hook != null && !r.Delegate) is { } route
                && plan.Body.Declaration is MethodDeclarationSyntax declaration
            )
            {
                var site =
                    route.Depth == 0
                        ? $"{plan.Method.ContainingType.Name} throws here."
                        : $"{plan.Name} throws here when called from {route.Start.Body.Name}.";
                HookFailures.Report(
                    changes,
                    plan.File,
                    declaration,
                    site,
                    thrown =>
                    {
                        bool Earlier(SyntaxNode node) =>
                            node.Span.End <= thrown.SpanStart
                            && node.FirstAncestorOrSelf<StatementSyntax>() is { Parent: BlockSyntax block } statement
                            && statement is ExpressionStatementSyntax or LocalDeclarationStatementSyntax
                            && block.Span.Contains(thrown.Span);
                        return plan.Moved.Any(c => c.Writes && Earlier(c.Node))
                            || graph
                                .Calls(plan.Method)
                                .Any(e =>
                                    e.Call.Parent is IAwaitOperation
                                    && Earlier(e.Call.Syntax)
                                    && plans.TryGetValue(e.To, out var helper)
                                    && helper.Moved.Any(c => c.Writes)
                                );
                    }
                );
            }
        }
    }
}
