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

    public static void Check(MethodPlan plan, IReadOnlyDictionary<IMethodSymbol, MethodPlan> plans, Bindings bindings)
    {
        string? DataType(MethodPlan owner, Storage call, IInvocationOperation? invocation)
        {
            var lookup = bindings.LookupValues(owner.Body, call.Element(owner.Body)).ToList();
            if (lookup is not [var value])
                return null;
            if (invocation != null && Symbol(value) is IParameterSymbol p && Same(p.ContainingSymbol, owner.Method))
                return Argument(invocation, p.Ordinal)?.ConstantValue.Value as string;
            return value.ConstantValue.Value as string;
        }

        var saves = new Dictionary<ISymbol, List<Save>>(SymbolEqualityComparer.Default);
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
                helper.Calls.Where(c => c.FormWrite).ToList() is [var write]
                && Symbol(write.Value("dataToSerialize")) is IParameterSymbol p
                && Same(p.ContainingSymbol, helper.Method)
            )
                Record(Argument(invocation, p.Ordinal), invocation.Syntax, DataType(helper, write, invocation));
        }
        foreach (var (local, writes) in saves)
        {
            if (
                Elements.Values(plan.Body, local).ToList() is not [var assignment]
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
                .Body.Operations.OfType<IAssignmentOperation>()
                .Where(a =>
                    a.Target.DescendantsAndSelf().OfType<ILocalReferenceOperation>().Any(l => Same(local, l.Local))
                )
                .Select(a => a.Syntax)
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
        var returns = helper
            .Body.Operations.OfType<IReturnOperation>()
            .Where(r =>
                !r.Syntax.Ancestors().Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            )
            .ToList();
        if (returns is not [var result])
            return null;
        var value = Strip(result.ReturnedValue);
        if (value is ICoalesceOperation coalesce)
            value = Strip(coalesce.Value);
        if (Symbol(value) is ILocalSymbol local && Elements.Values(helper.Body, local).ToList() is [var source])
            value = Strip(source);
        return value?.Syntax == call.Node ? call : null;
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
