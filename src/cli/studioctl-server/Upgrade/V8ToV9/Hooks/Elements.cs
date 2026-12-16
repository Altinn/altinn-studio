using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks.Identity;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal static class Elements
{
    public static IEnumerable<IOperation> Values(Body body, ISymbol symbol)
    {
        foreach (var op in body.Operations)
        {
            if (op is IVariableDeclaratorOperation { Initializer: { } init } v && Same(v.Symbol, symbol))
                yield return init.Value;
            if (op is ISimpleAssignmentOperation a && Same(Symbol(a.Target), symbol))
                yield return a.Value;
        }
    }

    private static IOperation? Parsed(IOperation? id)
    {
        if (id is not (IInvocationOperation { TargetMethod.Name: "Parse" or "TryParse" } or IObjectCreationOperation))
            return null;
        if (
            (id is IInvocationOperation i ? i.TargetMethod.ContainingType : id.Type)?.ToDisplayString() != "System.Guid"
        )
            return null;
        return
            Strip(Argument(id, 0)) is IPropertyReferenceOperation { Property.Name: "Id", Instance: { } owner }
            && owner.Type?.ToDisplayString() == "Altinn.Platform.Storage.Interface.Models.DataElement"
            ? Strip(owner)
            : null;
    }

    public static IOperation? Element(this Storage call, Body body)
    {
        if (call.Value("dataElement") is { } direct)
            return Strip(direct);
        var id = Strip(call.Value("dataId", "dataGuid", "dataElementId"));
        if (id is ILocalReferenceOperation local && Values(body, local.Local).ToList() is [var value])
            return Parsed(Strip(value)) ?? id;
        if (
            id is ILocalReferenceOperation parsed
            && body
                .Operations.OfType<IInvocationOperation>()
                .FirstOrDefault(i =>
                    i.TargetMethod.Name == "TryParse"
                    && i.Arguments.Any(a => a.Parameter?.RefKind == RefKind.Out && Same(Symbol(a.Value), parsed.Local))
                )
                is { } parse
        )
            return Parsed(parse) ?? id;
        return Parsed(id) ?? id;
    }

    public static string? Id(this Storage call, MethodPlan plan)
    {
        if (call.Arg("dataElement") is { } element)
            return plan.Keep(element);
        var id = call.Value("dataId", "dataGuid", "dataElementId");
        if (id == null)
            return null;
        return Parsed(Strip(id)) is { } owner
            ? plan.Keep(owner.Syntax)
            : $"new {plan.Type("Altinn.App.Core.Models.DataElementIdentifier", call.Node)}({plan.Keep(id.Syntax)})";
    }

    public static bool SameElement(Body body, Storage a, Storage b) =>
        a.Element(body) is { } x
        && b.Element(body) is { } y
        && (x.Syntax.IsEquivalentTo(y.Syntax) || Symbol(x) is { } symbol && Same(symbol, Symbol(y)));

    public static bool OwnerToken(this Storage call) =>
        call.Arg("authenticationMethod")
            is null
                or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression }
                or InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ServiceOwner" },
                    ArgumentList.Arguments.Count: 0
                };

    public static IEnumerable<IOperation> Lookups(IOperation value)
    {
        foreach (var op in value.DescendantsAndSelf())
        {
            if (op is IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals } b)
            {
                if (b.LeftOperand is IPropertyReferenceOperation { Property.Name: "DataType" })
                    yield return b.RightOperand;
                if (b.RightOperand is IPropertyReferenceOperation { Property.Name: "DataType" })
                    yield return b.LeftOperand;
            }
            if (
                op is IInvocationOperation
                {
                    TargetMethod.Name: "Equals",
                    Instance: IPropertyReferenceOperation { Property.Name: "DataType" },
                    Arguments: [var arg, ..]
                }
            )
                yield return arg.Value;
        }
    }
}

internal sealed class Bindings(Configuration config, Transition graph)
{
    public static string Join(IEnumerable<string> names, string conjunction = "and")
    {
        var items = names.ToList();
        return items.Count < 2
            ? string.Concat(items)
            : string.Join(", ", items.SkipLast(1)) + " " + conjunction + " " + items[^1];
    }

    public string[]? Constants(IOperation? value, int depth = 0)
    {
        if (value?.ConstantValue.Value is string text)
            return [text];
        if (
            depth > Transition.Limit
            || Strip(value) is not IParameterReferenceOperation { Parameter: { } parameter }
            || parameter.ContainingSymbol is not IMethodSymbol method
        )
            return null;
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in graph.Callers(method))
        {
            if (Constants(Argument(edge.Call, parameter.Ordinal), depth + 1) is not { } list)
                return null;
            result.UnionWith(list);
        }
        return result.Count == 0 ? null : [.. result];
    }

    public IEnumerable<IOperation> LookupValues(
        Body body,
        IOperation? element,
        int depth = 0,
        bool followCallers = true
    )
    {
        if (element == null || depth > Transition.Limit)
            return [];
        if (
            followCallers
            && element is IParameterReferenceOperation parameter
            && parameter.Parameter.ContainingSymbol is IMethodSymbol method
        )
            return graph
                .Callers(method)
                .SelectMany(edge =>
                    LookupValues(edge.From, Strip(Argument(edge.Call, parameter.Parameter.Ordinal)), depth + 1)
                );
        if (element is ILocalReferenceOperation local)
        {
            if (Elements.Values(body, local.Local).ToList() is [var init])
                return Elements.Lookups(init);
            if (
                body
                    .Operations.OfType<IForEachLoopOperation>()
                    .FirstOrDefault(l => l.Locals.Any(s => Same(s, local.Local))) is
                { } loop
            )
                return LookupValues(body, Strip(loop.Collection), depth + 1, followCallers);
        }
        return Elements.Lookups(element);
    }

    public string[]? LookupTypes(Body body, IOperation? element, bool followCallers = true)
    {
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in LookupValues(body, element, followCallers: followCallers))
        {
            if (Constants(value) is not { } names)
                return null;
            types.UnionWith(names);
        }
        return types.Count == 0 ? null : [.. types];
    }

    public string[] Types(Body body, Storage call)
    {
        if (call.Add)
            return Constants(call.Value("dataType", "dataTypeId", "dataTypeString")) ?? [];
        if (LookupTypes(body, call.Element(body)) is { } looked)
            return looked;
        var type = (call.Value("type") as ITypeOfOperation)?.TypeOperand ?? Strip(call.Value("dataToSerialize"))?.Type;
        if (type == null || type.SpecialType == SpecialType.System_Object)
            return [];
        return
        [
            .. config
                .Forms.Values.Where(f => f.Data.ClassRef == type.ToDisplayString())
                .Select(f => f.Data.Id)
                .Order(StringComparer.Ordinal),
        ];
    }

    private IEnumerable<SyntaxNode> Sites(Entry start, MethodPlan plan, SyntaxNode node)
    {
        if (start.Body == plan.Body)
        {
            yield return node;
            yield break;
        }
        var pending = new Queue<IMethodSymbol>([plan.Method]);
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        while (pending.TryDequeue(out var method))
        {
            if (!seen.Add(method))
                continue;
            foreach (var caller in graph.Callers(method))
            {
                if (caller.From == start.Body)
                    yield return caller.Call.Syntax;
                else if (graph.Routes.ContainsKey(caller.From.Method))
                    pending.Enqueue(caller.From.Method);
            }
        }
    }

    private (List<string> Tasks, bool End, HashSet<string> Services)? Current(MethodPlan plan, SyntaxNode node)
    {
        var tasks = new List<string>();
        var services = new HashSet<string>(StringComparer.Ordinal);
        bool end = false;
        foreach (var start in plan.Routes.Select(r => r.Start))
        {
            if (start.Hook is { Contract.Task: false })
            {
                end = true;
                continue;
            }
            if (start.Service)
            {
                var property =
                    start
                        .Body.Method.ContainingType.GetMembers("Type")
                        .FirstOrDefault()
                        ?.DeclaringSyntaxReferences.FirstOrDefault()
                        ?.GetSyntax() as PropertyDeclarationSyntax;
                var value =
                    property?.ExpressionBody?.Expression
                    ?? property?.Initializer?.Value
                    ?? property?.AccessorList?.Accessors.FirstOrDefault()?.ExpressionBody?.Expression;
                if (
                    value == null
                    || start
                        .Body.File.Semantics?.Compilation.GetSemanticModel(value.SyntaxTree)
                        .GetConstantValue(value)
                        .Value
                        is not string kind
                )
                    return null;
                var matches = config
                    .Tasks.Where(p => p.Value == kind)
                    .Select(p => p.Key)
                    .Order(StringComparer.Ordinal)
                    .ToList();
                if (matches.Count == 0)
                    return null;
                tasks.AddRange(matches);
                services.UnionWith(matches);
                continue;
            }
            var sites = Sites(start, plan, node).OrderBy(n => n.SpanStart).ToList();
            if (sites.Count == 0)
                return null;
            foreach (var site in sites)
            {
                if (start.Filter?.At(site).Ids is not { } ids)
                    return null;
                tasks.AddRange(ids);
            }
        }
        services.UnionWith(
            tasks.Where(t => config.Tasks.GetValueOrDefault(t) is "pdf" or "subformPdf" or "eFormidling" or "fiksArkiv")
        );
        return (tasks.Distinct().ToList(), end, services);
    }

    public bool CheckDelete(MethodPlan plan, Storage call)
    {
        var current = Current(plan, call.Node);
        return Types(plan.Body, call).Length == 0
            && config.Forms.Values.Any(f =>
                f.Tasks.Count > 0
                && (
                    current == null
                    || current.Value.End && !f.Delete
                    || current.Value.Tasks.Any(t => !f.Tasks.Contains(t))
                )
            );
    }

    public string? Refusal(MethodPlan plan, Storage call)
    {
        var ids = Types(plan.Body, call);
        var verb = call.Delete ? "deletes" : "writes";
        string member = call.Member;
        if (ids.Length == 0)
        {
            if (!plan.Calls.Any(c => c.Name == "UnlockDataElement" && Elements.SameElement(plan.Body, c, call)))
                return null;
            return $"{member} {verb} an element whose data type the upgrade could not tell. The method unlocks it first, so it belongs to another task: v8 locked a task's data when the task ended, and v9 refuses data element writes outside the type's tasks, in process transitions too. Make the write in a hook of a task the type is bound to, move the value to a data type bound to the task this code runs in (or one with no taskIds), or add that task to the type's taskIds.";
        }
        var forms = ids.Select(id => config.Forms.GetValueOrDefault(id)).OfType<Form>().ToList();
        if (forms.Any(f => f.Conflict))
            return $"{member} targets a data type with conflicting task bindings. Resolve taskId and taskIds before moving this write.";
        if (
            forms.Count != ids.Length
            || Current(plan, call.Node) is not var (tasks, end, services)
            || tasks.Count == 0 && !end
            || forms.Any(f => f.Tasks.Count == 0 || f.Tasks.Any(tasks.Contains) || end && call.Delete && f.Delete)
        )
            return null;
        var names = Join(ids, "or");
        var allowed = forms.SelectMany(f => f.Tasks).Distinct().ToList();
        if (tasks.Count == 0)
        {
            var action = call.Delete
                ? $"Set autoDeleteOnProcessEnd on {names} so that v9 deletes it when the process ends instead."
                : $"Make the write at the end of {Join(allowed, "or")} instead.";
            return $"{member} {verb} {names} at process end, when there is no current task; v9 refuses that for {(forms.Count == 1 ? "a type bound" : "types bound")} to {Join(allowed)}. {action}";
        }
        var text =
            $"{member} {verb} {names}, which is bound to {Join(allowed)}, while {Join(tasks, "or")} is the current task. v9 refuses data element writes outside the type's tasks, in process transitions too. Make the write in a hook of {Join(allowed, "or")}, move the value to a data type bound to {Join(tasks)} (or one with no taskIds), or add {Join(tasks)} to {names}'s taskIds.";
        var user = Join(tasks.Except(services), "or");
        if (user.Length == 0)
            return text;
        return text
            + $" That last option lets users edit it in {user}"
            + (
                forms.Any(f => f.Data.ClassRef != null && f.Data.EnablePdfCreation != false)
                    ? $", validates it at the end of {user} and adds it to that task's PDF."
                    : $" and validates it at the end of {user}."
            );
    }
}
