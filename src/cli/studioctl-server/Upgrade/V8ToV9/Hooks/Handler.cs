using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal static class Handler
{
    public static void Convert(Changes changes, Hook hook, bool multiple)
    {
        var original = hook.Declaration ?? throw new InvalidOperationException();
        HookFailures.Report(changes, hook.File, original, $"{hook.Type.Name} throws here.", _ => false);
        var file = hook.File;
        var model = hook.Model;
        var contract = hook.Contract;
        string Name(string name) =>
            TypeNames.Written(Contract.Namespace + name, original, model, changes.Names).ToString();
        string handler = Name(contract.Handler);
        string result = Name("HandlerResult");
        string ending = MethodBody.LineEnding(file.Root);
        var scope = contract.Task ? TaskScope.Analyze(original, model, hook.Method.Parameters[0]) : null;
        var guard = scope?.Redundant(original);
        var used = original.DescendantTokens().Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);
        string context = "context";
        if (used.Contains(context))
        {
            context = "hookContext";
            int suffix = 2;
            while (used.Contains(context))
                context = $"hookContext{suffix++}";
        }
        var locals = new List<StatementSyntax>();
        for (int i = 0; i <= contract.Instance; i++)
        {
            if (!Hook.Uses(original, hook.Method.Parameters[i], model, guard))
                continue;
            var parameter = original.ParameterList.Parameters[i];
            var path = i == contract.Instance ? "InstanceDataMutator.Instance" : "TaskId";
            locals.Add(ParseStatement($"{parameter.Type} {parameter.Identifier.Text} = {context}.{path};"));
        }

        var method = Results(original, model, result, ending);
        if (guard != null && method.Body != null)
            method = method.WithBody(method.Body.WithStatements(method.Body.Statements.RemoveAt(0)));
        if (locals.Count > 0)
            method = MethodBody.Prepend(method, locals, ending);
        var input = Parameter(Identifier(context))
            .WithType(ParseTypeName(Name("On" + contract.Event + "Context")).WithTrailingTrivia(Space))
            .WithLeadingTrivia(original.ParameterList.Parameters[0].GetLeadingTrivia());
        method = method
            .WithParameterList(method.ParameterList.WithParameters(SingletonSeparatedList(input)))
            .WithIdentifier(Identifier("Execute").WithTriviaFrom(method.Identifier))
            .WithReturnType(ParseTypeName($"{method.ReturnType}<{result}>").WithTriviaFrom(method.ReturnType));
        if (method.ExplicitInterfaceSpecifier is { } spec)
            method = method.WithExplicitInterfaceSpecifier(spec.WithName(ParseName(handler).WithTriviaFrom(spec.Name)));
        if (scope != null)
        {
            string prefix = multiple || method.ExplicitInterfaceSpecifier != null ? $"bool {handler}." : "public bool ";
            var filter =
                ParseMemberDeclaration($"{prefix}ShouldRunForTask(string taskId) => {scope.Condition("taskId")};")
                ?? throw new InvalidOperationException();
            var leading = method.GetLeadingTrivia();
            var count = leading
                .TakeWhile(t => t.Kind() is SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia)
                .Select((t, i) => t.IsKind(SyntaxKind.EndOfLineTrivia) ? i + 1 : 0)
                .DefaultIfEmpty()
                .Max();
            changes.Insert(
                original,
                filter
                    .WithLeadingTrivia(leading.Take(count).Append(Whitespace(MethodBody.Indentation(original))))
                    .WithTrailingTrivia(EndOfLine(ending))
            );
            method = method.WithLeadingTrivia(leading.Skip(count).Prepend(EndOfLine(ending)));
        }
        changes.Replace(file, original, method);
        changes.Retarget(file, (hook.Base ?? throw new InvalidOperationException()).Type, contract.Handler);
        foreach (var category in hook.Categories())
            changes.Retarget(file, category, contract.Handler);
    }

    private static MethodDeclarationSyntax Results(
        MethodDeclarationSyntax method,
        SemanticModel model,
        string result,
        string ending
    )
    {
        var success = ParseStatement($"return {result}.Success();");
        ExpressionSyntax Completed(ExpressionSyntax e) =>
            ParseExpression($"{((MemberAccessExpressionSyntax)e).Expression}.FromResult<{result}>({result}.Success())")
                .WithTriviaFrom(e);
        static StatementSyntax Await(ExpressionSyntax task)
        {
            var operand = task.WithoutTrivia();
            if (
                task
                is not (
                    InvocationExpressionSyntax
                    or MemberAccessExpressionSyntax
                    or ConditionalAccessExpressionSyntax
                    or ElementAccessExpressionSyntax
                    or SimpleNameSyntax
                    or ParenthesizedExpressionSyntax
                )
            )
                operand = ParenthesizedExpression(operand);
            return ExpressionStatement(AwaitExpression(operand.WithLeadingTrivia(Space)));
        }
        bool isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
        if (method.ExpressionBody is { } arrow)
        {
            var e = arrow.Expression;
            if (e is ThrowExpressionSyntax)
                return method;
            if (!isAsync && TaskScope.Completed(e, model))
                return method.WithExpressionBody(arrow.WithExpression(Completed(e)));
            method = MethodBody.Block(method, [isAsync ? ExpressionStatement(e) : Await(e), success], ending);
        }
        else if (method.Body is { } body)
        {
            var returns = body.DescendantNodes(n =>
                    n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                )
                .OfType<ReturnStatementSyntax>()
                .ToArray();
            bool Done(ReturnStatementSyntax r) => r.Expression == null || TaskScope.Completed(r.Expression, model);
            if (!isAsync && returns.All(Done))
                return method.ReplaceNodes(
                    returns,
                    (r, _) => r.WithExpression(Completed(r.Expression ?? throw new InvalidOperationException()))
                );
            method = method.TrackNodes(returns);
            foreach (var r in returns)
            {
                var current = method.GetCurrentNode(r) ?? throw new InvalidOperationException();
                if (Done(r))
                {
                    method = method.ReplaceNode(current, success.WithTriviaFrom(r));
                    continue;
                }
                var work = Await(r.Expression ?? throw new InvalidOperationException());
                if (r.Parent is BlockSyntax or SwitchSectionSyntax)
                    method = method.ReplaceNode(
                        current,
                        [
                            work.WithLeadingTrivia(r.GetLeadingTrivia()).WithTrailingTrivia(EndOfLine(ending)),
                            success
                                .WithLeadingTrivia(
                                    r.GetLeadingTrivia().Where(t => t.IsKind(SyntaxKind.WhitespaceTrivia)).TakeLast(1)
                                )
                                .WithTrailingTrivia(r.GetTrailingTrivia()),
                        ]
                    );
                else
                    method = method.ReplaceNode(
                        current,
                        Block(
                                work.WithLeadingTrivia(Space).WithTrailingTrivia(Space),
                                success.WithTrailingTrivia(Space)
                            )
                            .WithTriviaFrom(r)
                    );
            }
            if (
                isAsync
                && (
                    body.Statements.Count == 0
                    || model.AnalyzeControlFlow(body.Statements[0], body.Statements[^1])?.EndPointIsReachable == true
                )
            )
            {
                var indent =
                    body.Statements.Count == 0
                        ? MethodBody.Inner(method)
                        : body.Statements[^1]
                            .GetLeadingTrivia()
                            .LastOrDefault(t => t.IsKind(SyntaxKind.WhitespaceTrivia))
                            .ToString();
                method = method.AddBodyStatements(
                    success.WithLeadingTrivia(Whitespace(indent)).WithTrailingTrivia(EndOfLine(ending))
                );
            }
        }
        if (isAsync)
            return method;
        var keyword = Token(SyntaxKind.AsyncKeyword).WithTrailingTrivia(Space);
        if (method.Modifiers.Count != 0)
            return method.AddModifiers(keyword);
        return method
            .WithReturnType(method.ReturnType.WithoutLeadingTrivia())
            .AddModifiers(keyword.WithLeadingTrivia(method.ReturnType.GetLeadingTrivia()));
    }
}
