using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxKind;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

/// <summary>The tasks that can reach each statement and those on which the hook can have effects.
/// An unknown set includes every task. A negative test can narrow the other branch only.</summary>
internal sealed class TaskScope(SemanticModel model, IParameterSymbol parameter)
{
    internal readonly record struct Tasks(IReadOnlyList<string>? Ids)
    {
        public static Tasks None => new([]);

        public static Tasks operator |(Tasks a, Tasks b) =>
            a.Ids == null || b.Ids == null ? default : new([.. a.Ids.Union(b.Ids)]);

        public static Tasks operator &(Tasks a, Tasks b) =>
            (a.Ids, b.Ids) switch
            {
                (null, _) => b,
                (_, null) => a,
                _ => new([.. a.Ids.Intersect(b.Ids)]),
            };
    }

    private readonly Dictionary<StatementSyntax, Tasks> _at = [];
    private readonly Dictionary<string, (string Code, string[]? Set)> _names = new(StringComparer.Ordinal);
    private Tasks _effects = Tasks.None;

    public static TaskScope Analyze(MethodDeclarationSyntax method, SemanticModel model, IParameterSymbol parameter)
    {
        var scope = new TaskScope(model, parameter);
        if (method.Body is { } body)
            scope.Visit(body, default);
        else if (method.ExpressionBody is { } arrow)
            scope.Test(arrow.Expression, default);
        return scope;
    }

    public Tasks At(SyntaxNode node)
    {
        foreach (var statement in node.AncestorsAndSelf().OfType<StatementSyntax>())
            if (_at.TryGetValue(statement, out var tasks))
                return tasks;
        return default;
    }

    public string Condition(string name)
    {
        if (_effects.Ids is not { } ids)
            return "true";
        if (ids.Count == 0)
            return "false";
        return string.Join(
            " || ",
            ids.Select(id =>
                {
                    var (code, set) = _names[id];
                    if (set == null)
                        return $"{name} == {code}";
                    return set.All(ids.Contains)
                        ? $"{code}.Contains({name})"
                        : $"{name} == {SymbolDisplay.FormatLiteral(id, true)}";
                })
                .Distinct(StringComparer.Ordinal)
        );
    }

    public IfStatementSyntax? Redundant(MethodDeclarationSyntax method)
    {
        if (
            method.Body?.Statements.FirstOrDefault() is not IfStatementSyntax { Else: null } guard
            || guard.Statement
                is not (
                    ReturnStatementSyntax { Expression: null }
                    or BlockSyntax { Statements: [ReturnStatementSyntax { Expression: null }] }
                )
            || guard.DescendantTrivia().Any(t => t.Kind() is not (WhitespaceTrivia or EndOfLineTrivia))
        )
            return null;
        var condition = guard.Condition;
        if (
            condition
                is PrefixUnaryExpressionSyntax
                {
                    RawKind: (int)LogicalNotExpression,
                    Operand: InvocationExpressionSyntax call
                }
            && call.IsEquivalentTo(SyntaxFactory.ParseExpression(Condition(parameter.Name)))
        )
            return guard;
        if (
            _effects.Ids is not [var id]
            || condition
                is not (
                    BinaryExpressionSyntax { RawKind: (int)NotEqualsExpression }
                    or PrefixUnaryExpressionSyntax
                    {
                        RawKind: (int)LogicalNotExpression,
                        Operand: InvocationExpressionSyntax
                        {
                            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Equals" },
                            ArgumentList.Arguments.Count: 1
                        }
                    }
                )
        )
            return null;
        return Test(condition, Tasks.None).No.Ids is [var value] && value == id ? guard : null;
    }

    private Tasks Visit(StatementSyntax statement, Tasks input)
    {
        _at[statement] = input;
        if (input.Ids is [])
            return input;
        switch (statement)
        {
            case BlockSyntax block:
                return block.Statements.Aggregate(input, (tasks, s) => Visit(s, tasks));
            case IfStatementSyntax branch:
                var (yes, no) = Test(branch.Condition, input);
                return Visit(branch.Statement, input & yes)
                    | (branch.Else == null ? input & no : Visit(branch.Else.Statement, input & no));
            case SwitchStatementSyntax selection:
                Test(selection.Expression, input);
                foreach (var section in selection.Sections)
                {
                    var cases = Tasks.None;
                    foreach (var label in section.Labels)
                        cases |= label is CaseSwitchLabelSyntax item ? Constant(item.Value) : default;
                    var current = IsTask(selection.Expression) ? input & cases : input;
                    foreach (var child in section.Statements)
                        current = Visit(child, current);
                }
                break;
            case TryStatementSyntax attempt:
                var after = Visit(attempt.Block, input);
                foreach (var handler in attempt.Catches)
                    after |= Visit(handler.Block, input);
                if (attempt.Finally != null)
                    Visit(attempt.Finally.Block, input);
                return after;
            case CommonForEachStatementSyntax loop:
                Test(loop.Expression, input);
                Visit(loop.Statement, input);
                break;
            case LabeledStatementSyntax label:
                return Visit(label.Statement, input);
            case LocalDeclarationStatementSyntax local when local.UsingKeyword.IsKind(None):
                foreach (var v in local.Declaration.Variables)
                    if (v.Initializer != null)
                        Test(v.Initializer.Value, input);
                break;
            case ExpressionStatementSyntax expression:
                if (!Completed(expression.Expression, model))
                    Test(expression.Expression, input);
                break;
            case ReturnStatementSyntax returned:
                if (returned.Expression is { } result && !Completed(result, model))
                    Test(result, input);
                return Tasks.None;
            case BreakStatementSyntax or ContinueStatementSyntax:
                return Tasks.None;
            case EmptyStatementSyntax or LocalFunctionStatementSyntax:
                break;
            default:
                _effects |= input;
                if (statement is UsingStatementSyntax resource)
                    Visit(resource.Statement, input);
                if (statement is ThrowStatementSyntax)
                    return Tasks.None;
                break;
        }
        return input;
    }

    public static bool Completed(ExpressionSyntax expression, SemanticModel semantics) =>
        (expression is AwaitExpressionSyntax a ? a.Expression : expression) is MemberAccessExpressionSyntax access
        && semantics.GetSymbolInfo(access).Symbol is IPropertySymbol { Name: "CompletedTask" } p
        && p.ContainingType.ToDisplayString() == "System.Threading.Tasks.Task";

    // Analyze a condition and its effects together. Short circuiting also limits the effects of the right operand.
    private (Tasks Yes, Tasks No) Test(ExpressionSyntax e, Tasks input)
    {
        switch (e)
        {
            case ParenthesizedExpressionSyntax paren:
                return Test(paren.Expression, input);
            case PrefixUnaryExpressionSyntax { RawKind: (int)LogicalNotExpression } inverse:
                var (yes, no) = Test(inverse.Operand, input);
                return (no, yes);
            case BinaryExpressionSyntax binary when binary.Kind() is LogicalAndExpression or LogicalOrExpression:
                var left = Test(binary.Left, input);
                bool and = binary.IsKind(LogicalAndExpression);
                var right = Test(binary.Right, input & (and ? left.Yes : left.No));
                return and ? (left.Yes & right.Yes, left.No | right.No) : (left.Yes | right.Yes, left.No & right.No);
            case BinaryExpressionSyntax comparison when comparison.Kind() is EqualsExpression or NotEqualsExpression:
                var match = Compare(comparison.Left, comparison.Right);
                if (match.Ids != null)
                    return comparison.IsKind(EqualsExpression) ? (match, default) : (default, match);
                break;
            case InvocationExpressionSyntax call when Match(call) is { Ids: not null } tasks:
                return (tasks, default);
        }
        if (
            e.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax)
                .Any(n =>
                    n
                        is InvocationExpressionSyntax
                            or AwaitExpressionSyntax
                            or AssignmentExpressionSyntax
                            or BaseObjectCreationExpressionSyntax
                            or ThrowExpressionSyntax
                    || n.Kind()
                        is PreIncrementExpression
                            or PreDecrementExpression
                            or PostIncrementExpression
                            or PostDecrementExpression
                )
        )
            _effects |= input;
        return default;
    }

    private bool IsTask(ExpressionSyntax e) => RemovableHook.Same(model.GetSymbolInfo(e).Symbol, parameter);

    private Tasks Compare(ExpressionSyntax left, ExpressionSyntax right) =>
        (IsTask(left), IsTask(right)) switch
        {
            (true, _) => Constant(right),
            (_, true) => Constant(left),
            _ => default,
        };

    private Tasks Constant(ExpressionSyntax e)
    {
        if (model.GetConstantValue(e).Value is not string id)
            return default;
        bool local = e.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(n => model.GetSymbolInfo(n).Symbol is ILocalSymbol or IParameterSymbol);
        _names.TryAdd(id, (local ? SymbolDisplay.FormatLiteral(id, true) : e.ToString(), null));
        return new([id]);
    }

    private Tasks Match(InvocationExpressionSyntax call)
    {
        if (
            call.Expression is not MemberAccessExpressionSyntax access
            || model.GetSymbolInfo(call).Symbol is not IMethodSymbol method
        )
            return default;
        var args = call.ArgumentList.Arguments.Select(a => a.Expression).ToList();
        if (method.Name == "Equals" && method.ContainingType.SpecialType == SpecialType.System_String)
        {
            if (!method.IsStatic)
                args.Insert(0, access.Expression);
            if (
                args.Count == 2
                || args.Count == 3
                    && model.GetTypeInfo(args[2]).Type?.ToDisplayString() == "System.StringComparison"
                    && model.GetConstantValue(args[2]).Value
                        is (int)StringComparison.Ordinal
                            or (int)StringComparison.InvariantCulture
                            or (int)StringComparison.CurrentCulture
            )
                return Compare(args[0], args[1]);
        }
        if (
            method.Name != "Contains"
            || args is not [var argument]
            || !IsTask(argument)
            || model.GetSymbolInfo(access.Expression).Symbol
                is not IFieldSymbol { IsStatic: true, IsReadOnly: true, DeclaringSyntaxReferences: [var reference] }
            || reference.GetSyntax() is not VariableDeclaratorSyntax { Initializer.Value: { } initializer }
        )
            return default;
        IEnumerable<ExpressionSyntax>? items = initializer switch
        {
            CollectionExpressionSyntax c when c.Elements.All(x => x is ExpressionElementSyntax) => c
                .Elements.Cast<ExpressionElementSyntax>()
                .Select(x => x.Expression),
            ArrayCreationExpressionSyntax a => a.Initializer?.Expressions,
            ImplicitArrayCreationExpressionSyntax a => a.Initializer.Expressions,
            BaseObjectCreationExpressionSyntax { ArgumentList: null or { Arguments.Count: 0 }, Initializer: { } list }
                when list.IsKind(CollectionInitializerExpression) => list.Expressions,
            _ => null,
        };
        if (items == null)
            return default;
        var source = model.Compilation.GetSemanticModel(initializer.SyntaxTree);
        var values = items.Select(item => source.GetConstantValue(item).Value as string).ToList();
        if (values.Contains(null))
            return default;
        var ids = values.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        foreach (var id in ids)
            _names.TryAdd(id, (access.Expression.ToString(), ids));
        return new(ids);
    }
}
