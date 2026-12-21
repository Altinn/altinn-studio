using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks.Identity;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed partial class Operations
{
    private void WriteForm(Storage call)
    {
        if (call.Arg("dataToSerialize") is not { } data || call.Id(plan) is not { } id)
        {
            Leave(call, "the upgrade did not recognize its arguments");
            return;
        }
        var lookup = binding.LookupTypes(plan.Body, call.Element(plan.Body));
        foreach (var route in plan.Routes)
        {
            var adds = plans
                .Values.Where(p => p.Routes.Any(r => r.Start == route.Start))
                .SelectMany(p => p.Calls)
                .Where(c => c.Name == "InsertFormData");
            foreach (var add in adds)
            {
                var type = add.Value("dataType", "dataTypeString", "dataTypeId");
                if (lookup is { Length: > 0 } && type?.ConstantValue.Value is string name && !lookup.Contains(name))
                    continue;
                var others = plan
                    .Routes.Where(r => r.Start != route.Start)
                    .Select(r => r.Start.Body.Name)
                    .Distinct()
                    .ToList();
                var extra = others.Count == 0 ? "" : $", and also from {string.Join(", ", others)}";
                plan.Manual(
                    call.Node,
                    $"{plan.Name} writes {type?.Syntax.ToString() ?? "a form"} right after {route.Start.Body.Name} added it{extra}; in v9 an added element is saved as it is at the end of the step, and ReplaceFormData cannot target it. Give the add path its own code that changes the object it passes to AddFormDataElement."
                );
                return;
            }
        }
        if (call.Nested)
        {
            Leave(call, "move the write out of the nested function and await ReplaceFormData in the enclosing method");
            return;
        }
        if (call.Statement is not { } statement || !call.Discarded && !call.Unused)
        {
            Leave(
                call,
                "ReplaceFormData returns no DataElement. Review how the result is used before replacing the write"
            );
            return;
        }
        // An extension method, called as one where the name of its class alone means that class.
        string extension = plan.Type("Altinn.App.Core.Features.IInstanceDataMutatorExtensions", call.Node);
        var replace = extension.StartsWith("global::", StringComparison.Ordinal)
            ? $"{extension}.ReplaceFormData({M}, {id}, {plan.Keep(data)})"
            : $"{M}.ReplaceFormData({id}, {plan.Keep(data)})";
        plan.Lines(statement, plan.Async ? $"await {replace};" : $"{replace}.GetAwaiter().GetResult();");
        plan.Move(
            call,
            $"{call.Member} now makes {data} the element's form with {M}.ReplaceFormData. v8 saved {data} as it was here; v9 saves it as it is when the step ends, so later changes to it are saved too."
        );
    }

    private void ReadForm(Storage call)
    {
        if (call.Id(plan) is not { } id)
        {
            plan.Warn(
                call.Node,
                $"{call.Member} still reads Storage directly in {EntryName}: the upgrade did not recognize the element it reads. The read works while the process is transitioning, but it does not see what the step changed before it."
            );
            return;
        }
        var generic = call.Node.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax g } => g.TypeArgumentList.ToString(),
            GenericNameSyntax g => g.TypeArgumentList.ToString(),
            _ => "",
        };
        plan.Expression(call.Task, $"{M}.GetFormData{generic}({id})");
        var reads = $"{call.Member} now reads the form with {M}.GetFormData";
        plan.Move(call, "");
        if (ReadOnly(call))
        {
            if (
                plan.Calls.Any(other =>
                    other != call
                    && other.Name == "GetFormData"
                    && identity.Target(other).Kind == Part.Instance
                    && SameId(call, other)
                    && !ReadOnly(other)
                )
            )
                plan.Manual(
                    call.Node,
                    reads
                        + ", which returns the same object as the other read of this element in this method, so it sees the changes made through that one. v8 read the form as it was stored; read the values this code needs before the form is changed.",
                    onMove: true
                );
            else
                plan.Warn(call.Node, reads + ".", onMove: true);
            return;
        }
        var local = ReadLocal(call);
        if (local != null && SingleWrite(plan.Body, local))
        {
            var aliases = Aliases(local);
            var uses = Uses(aliases, call).ToList();
            var writes = plan
                .Calls.Where(w => w.FormWrite && w.Node.SpanStart > call.Node.SpanStart && SameId(w, call))
                .ToList();
            if (
                writes.FirstOrDefault() is { } write
                && write.Statement is { } statement
                && write.Discarded
                && !write.Nested
                && !_leave.Contains(write)
                && write.OwnerToken()
                && identity.Target(write).Kind == Part.Instance
                && Symbol(write.Value("dataToSerialize")) is { } symbol
                && aliases.Contains(symbol)
                && CanOmit(call, write, statement, uses)
            )
            {
                _redundant.Add(write);
                plan.Lines(statement);
                plan.Warn(
                    call.Node,
                    reads
                        + $", and the write back at line {CSharpFile.Line(write.Node)} was removed: the transition saves the changed form.",
                    onMove: true
                );
                return;
            }
            if (writes.Count == 0 && uses.Any(u => u is IAssignmentOperation or IIncrementOrDecrementOperation))
            {
                plan.Manual(
                    call.Node,
                    reads
                        + (
                            uses.Any(u => u is IArgumentOperation)
                                ? ". v9 saves changes to this model even if the helper did not write them in v8. Check which changes should be saved."
                                : ", which returns the model the transition saves. The code changes it and never writes it: v8 dropped those changes, v9 saves them. Remove the changes if they should stay unsaved."
                        ),
                    onMove: true
                );
                return;
            }
        }
        plan.Warn(
            call.Node,
            reads
                + ", which returns the model the transition saves: a change to it is saved also where the code does not write it. v8 saved only what the code wrote.",
            onMove: true
        );
    }

    private bool ReadOnly(Storage call)
    {
        if (ReadLocal(call) is { } local)
            return SingleWrite(plan.Body, local) && !Uses(Aliases(local), call).Any();
        if (call.Discarded)
            return true;
        var value = Consumer(call.Operation);
        var top = value;
        while (
            top.Parent is IMemberReferenceOperation member && member.Instance == top
            || top.Parent is IArrayElementReferenceOperation array && array.ArrayReference == top
            || top.Parent is IConditionalAccessOperation conditional && conditional.Operation == top
        )
            top = top.Parent;
        return top != value
            && (top.Type?.IsValueType == true || top.Type?.SpecialType == SpecialType.System_String)
            && top.Parent
                is not (
                    IIncrementOrDecrementOperation
                    or IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out }
                )
            && !(top.Parent is IAssignmentOperation assignment && assignment.Target == top);
    }

    private static IOperation Consumer(IOperation value)
    {
        while (value.Parent is IAwaitOperation or IConversionOperation or IParenthesizedOperation)
            value = value.Parent;
        return value;
    }

    internal static ILocalSymbol? ReadLocal(Storage call)
    {
        var value = Consumer(call.Operation);
        return value.Parent switch
        {
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation variable } => variable.Symbol,
            ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } assignment
                when assignment.Value == value => target.Local,
            _ => null,
        };
    }

    internal static bool SingleWrite(Body body, ILocalSymbol local) =>
        body.Operations.Count(op =>
            op switch
            {
                IVariableDeclaratorOperation v => Same(v.Symbol, local),
                ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } => Same(target.Local, local),
                IArgumentOperation
                {
                    Parameter.RefKind: RefKind.Ref or RefKind.Out,
                    Value: ILocalReferenceOperation argument
                } => Same(argument.Local, local),
                _ => false,
            }
        ) == 1;

    private HashSet<ISymbol> Aliases(ILocalSymbol local)
    {
        var aliases = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { local };
        foreach (var operation in plan.Body.Operations)
        {
            if (
                operation is IVariableDeclaratorOperation { Initializer: { } init } v
                && Symbol(init.Value) is { } source
                && aliases.Contains(source)
            )
                aliases.Add(v.Symbol);
            if (operation is IIsPatternOperation test && Symbol(test.Value) is { } tested && aliases.Contains(tested))
                foreach (var pattern in test.Pattern.DescendantsAndSelf().OfType<IDeclarationPatternOperation>())
                    if (pattern.DeclaredSymbol is { } declared)
                        aliases.Add(declared);
        }
        return aliases;
    }

    private IEnumerable<IOperation> Uses(HashSet<ISymbol> aliases, Storage read)
    {
        foreach (var use in plan.Body.Operations.OfType<ILocalReferenceOperation>())
        {
            if (!aliases.Contains(use.Local) || use.Syntax.SpanStart <= read.Node.Span.End)
                continue;
            IOperation current = use;
            while (
                current.Parent
                    is IConversionOperation
                        or IParenthesizedOperation
                        or IPropertyReferenceOperation
                        or IFieldReferenceOperation
                        or IArrayElementReferenceOperation
            )
                current = current.Parent;
            if (current.Parent is IAssignmentOperation assignment && assignment.Target == current)
                yield return assignment;
            else if (current.Parent is IIncrementOrDecrementOperation increment)
                yield return increment;
            // A loop can change the form through an item without assigning to the form itself.
            else if (current.Parent is IForEachLoopOperation loop && loop.Collection == current)
                yield return current;
            else if (current.Parent is IInvocationOperation invocation)
                yield return invocation;
            else if (
                current.Parent is IArgumentOperation argument
                && current.Type?.SpecialType is SpecialType.None or SpecialType.System_Object
            )
                yield return argument;
            else if (current.Parent is IReturnOperation or IAssignmentOperation)
                yield return current;
        }
    }

    private bool CanOmit(Storage read, Storage write, StatementSyntax statement, List<IOperation> uses)
    {
        if (statement.Parent is not BlockSyntax block || Diagnostics.Catches(statement))
            return false;
        int start = statement.SpanStart;
        foreach (var op in uses.Where(u => !write.Node.Span.Contains(u.Syntax.Span)))
        {
            if (
                !block.Span.Contains(op.Syntax.Span)
                || op.Syntax.SpanStart > statement.SpanStart
                || op.Syntax.Ancestors()
                    .Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                || op.Parent is IAssignmentOperation or IReturnOperation
            )
                return false;
            start = Math.Min(start, op.Syntax.SpanStart);
        }
        if (
            block
                .DescendantNodes()
                .Any(n =>
                    n.SpanStart >= start
                    && n.SpanStart < statement.SpanStart
                    && n
                        is ReturnStatementSyntax
                            or BreakStatementSyntax
                            or ContinueStatementSyntax
                            or GotoStatementSyntax
                            or YieldStatementSyntax
                )
        )
            return false;
        return !plan.Calls.Any(c =>
            c.Name == "GetFormData"
            && c.Node.SpanStart > read.Node.SpanStart
            && c.Node.SpanStart < write.Node.SpanStart
            && SameId(read, c)
        );
    }
}
