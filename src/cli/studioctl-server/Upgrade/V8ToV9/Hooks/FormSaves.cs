using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks.Identity;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

/// <summary>A mutator read returns a live model. Check where v8 would have saved the same local,
/// including one level of app helpers that return the read model or write a parameter.</summary>
internal static class FormSaves
{
    private sealed record Save(SyntaxNode Site, string? Type);

    public static void Check(MethodPlan plan, IReadOnlyDictionary<IMethodSymbol, MethodPlan> plans)
    {
        string? DataType(MethodPlan owner, Storage call, IInvocationOperation? invocation)
        {
            var lookup = Bindings.LookupValues(owner.Body, call.Element(owner.Body)).ToList();
            if (lookup is not [var value])
                return null;
            if (invocation != null && Symbol(value) is IParameterSymbol p && Same(p.ContainingSymbol, owner.Method))
                return Argument(invocation, p.Ordinal)?.ConstantValue.Value as string;
            return value.ConstantValue.Value as string;
        }

        var saves = new Dictionary<ILocalSymbol, List<Save>>(SymbolEqualityComparer.Default);
        void Record(IOperation? value, SyntaxNode node, string? type)
        {
            if (Symbol(value) is not ILocalSymbol local)
                return;
            if (!saves.TryGetValue(local, out var list))
                saves[local] = list = [];
            list.Add(new(node, type));
        }
        foreach (var call in plan.Calls.Where(c => c.FormWrite))
            Record(call.Value("dataToSerialize"), call.Node, DataType(plan, call, null));
        foreach (var invocation in plan.Body.Operations.OfType<IInvocationOperation>())
        {
            if (!plans.TryGetValue(invocation.TargetMethod.OriginalDefinition, out var helper) || helper == plan)
                continue;
            if (
                helper.Moved.Where(c => c.FormWrite).ToList() is [var write]
                && Symbol(write.Value("dataToSerialize")) is IParameterSymbol p
                && Same(p.ContainingSymbol, helper.Method)
            )
                Record(Argument(invocation, p.Ordinal), invocation.Syntax, DataType(helper, write, invocation));
        }
        foreach (var (local, writes) in saves)
        {
            if (
                !Operations.SingleWrite(plan.Body, local)
                || Elements.Values(plan.Body, local).ToList() is not [var assignment]
                || Strip(assignment) is not IInvocationOperation read
            )
                continue;
            string? from;
            if (plan.Moved.FirstOrDefault(c => c.Name == "GetFormData" && c.Node == read.Syntax) is { } direct)
                from = DataType(plan, direct, null);
            else if (
                plans.TryGetValue(read.TargetMethod.OriginalDefinition, out var helper)
                && Returned(helper) is { } returned
            )
                from = DataType(helper, returned, read);
            else
                continue;
            var changes = plan
                .Body.Operations.Select(op =>
                    op switch
                    {
                        IAssignmentOperation assignment => assignment.Target,
                        IIncrementOrDecrementOperation increment => increment.Target,
                        _ => null,
                    }
                )
                .OfType<IOperation>()
                .Where(target =>
                    target is not ILocalReferenceOperation
                    && target.Descendants().OfType<ILocalReferenceOperation>().Any(l => Same(local, l.Local))
                )
                .Select(target => target.Parent?.Syntax)
                .OfType<SyntaxNode>()
                .ToList();
            foreach (var write in writes)
            {
                var previous = changes
                    .Where(c => c.SpanStart > read.Syntax.Span.End && c.SpanStart < write.Site.SpanStart)
                    .ToList();
                if (previous.Count == 0)
                    continue;
                if (
                    writes.Count == 1
                    && previous.Select(c => Exit(c, write.Site)).FirstOrDefault(n => n != null) is { } exit
                )
                    plan.Manual(
                        exit,
                        $"This return skips the write of {local.Name}. v9 saves changes made to {local.Name} before the return. To keep the v8 behavior, change a copy and save it only on the original write path."
                    );
                if (
                    from == null
                    || write.Type == null
                    || writes.Any(w => w.Type == from && w.Site.SpanStart > previous[^1].SpanStart)
                )
                    continue;
                plan.Manual(
                    write.Site,
                    $"{local.Name} is read from {from}, changed and written to {write.Type}. v8 saved the changes in {write.Type} only; v9 saves them in {from} too, since {plan.Mutator}.GetFormData returns the model the transition saves. To keep {from} as it was, change a copy of {local.Name}."
                );
            }
        }
    }

    private static Storage? Returned(MethodPlan helper)
    {
        if (helper.Moved.Where(c => c.Name == "GetFormData").ToList() is not [var call])
            return null;
        var model = Operations.ReadLocal(call);
        foreach (var result in helper.Body.Operations.OfType<IReturnOperation>())
        {
            var value = Strip(result.ReturnedValue);
            if (value is ICoalesceOperation coalesce)
                value = Strip(coalesce.Value);
            if (value == call.Operation || model != null && Same(Symbol(value), model))
                return call;
        }
        return null;
    }

    private static SyntaxNode? Exit(SyntaxNode change, SyntaxNode write)
    {
        if (
            change.Parent is not ExpressionStatementSyntax { Parent: BlockSyntax scope }
            || write.FirstAncestorOrSelf<StatementSyntax>()?.Parent is not BlockSyntax outer
            || !outer.Span.Contains(scope.Span)
            || change.Ancestors().Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
        )
            return null;
        return scope
            .Statements.OfType<IfStatementSyntax>()
            .Where(g => g.SpanStart > change.Span.End && g.Span.End <= write.SpanStart)
            .Select(g => g.Statement is BlockSyntax { Statements: [var only] } ? only : g.Statement)
            .FirstOrDefault(s => s is ReturnStatementSyntax { Expression: null });
    }
}
