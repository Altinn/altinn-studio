using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks.Identity;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed partial class Operations
{
    // Evaluate the whole initializer before changing the instance. A later value may depend on a key set earlier.
    private void ValuesWrite(Storage call)
    {
        bool texts = !call.Values;
        var field = texts ? "PresentationTexts" : "DataValues";
        var dictionary = texts ? "presentationFields" : "dataFields";
        var derived = texts ? config.Texts : config.Values;
        if (texts ? config.InvalidTexts : config.InvalidValues)
        {
            Leave(call, $"the upgrade could not determine which keys {dictionary} in applicationmetadata.json derives");
            return;
        }
        string target = $"{M}.Instance.{field}";
        var before = new List<string>();
        var lines = new List<string>();
        bool editedInstance = false;
        var pending = new Dictionary<StatementSyntax, string[]>();
        var pairs = new List<(IOperation Key, IOperation Value)>();
        if (call.Name == "UpdateDataValue")
        {
            if (call.Value("key") is not { } key || call.Value("value") is not { } value)
            {
                Leave(call, "the upgrade did not recognize its arguments");
                return;
            }
            pairs.Add((key, value));
        }
        else if (
            call.Value("dataValues", "presentationTexts") is { } argument
            && call.Arg("dataValues", "presentationTexts") is { } expression
        )
        {
            bool wrapped = argument.Type?.Name is "DataValues" or "PresentationTexts";
            if (IsValues(argument))
            {
                if (!InstanceEdits(call, pending, Entry))
                    return;
                editedInstance = true;
            }
            else if (Literal(argument, wrapped) is var (entries, local) && entries != null)
            {
                pairs = entries;
                if (local != null)
                    pending[local] = [];
            }
            else
            {
                string key = plan.Fresh("key"),
                    value = plan.Fresh("value");
                string source = wrapped ? plan.Receiver(expression) : plan.Keep(expression);
                if (wrapped)
                    source += texts ? ".Texts" : ".Values";
                lines.Add($"foreach (var ({key}, {value}) in {source}) {{ ({target} ??= new())[{key}] = {value}; }}");
                if (derived.Count > 0)
                    plan.Warn(
                        call.Node,
                        $"the keys set here are known only at run time; the save fails the step when one of them is a key that {dictionary} in applicationmetadata.json derives ({string.Join(", ", derived.Keys)}).",
                        onMove: true
                    );
            }
        }
        else
        {
            Leave(call, "the upgrade did not recognize its arguments");
            return;
        }
        string Capture(IOperation item, string name, string type)
        {
            if (pairs.Count <= 1 || item.ConstantValue.HasValue)
                return plan.Keep(item.Syntax);
            var local = plan.Fresh(name);
            before.Add($"{type} {local} = {plan.Keep(item.Syntax)};");
            return local;
        }
        foreach (var (key, value) in pairs)
        {
            if (Entry(key, value) is not { } entry)
                return;
            lines.AddRange(entry);
        }

        string[]? Entry(IOperation key, IOperation value)
        {
            if (key.ConstantValue.Value is string id && derived.TryGetValue(id, out var derivedField))
            {
                var path = derivedField.Path;
                if (!string.Equals(ModelPath(value), path, StringComparison.OrdinalIgnoreCase))
                {
                    Leave(
                        call,
                        $"it sets {(texts ? "presentation text" : "data value")} {id}, which {dictionary} derives from {path}; v9 does not allow both. Remove one"
                    );
                    return null;
                }
                plan.Warn(
                    call.Node,
                    $"dropped {id}: {dictionary} in applicationmetadata.json derives it from {path} already.",
                    onMove: true
                );
                return [];
            }
            return [$"({target} ??= new())[{Capture(key, "key", "string")}] = {Capture(value, "value", "string?")};"];
        }

        bool drop =
            call.Result.Parent is AssignmentExpressionSyntax assignment
            && identity.Of(plan.File.Semantics?.GetOperation(assignment.Left)) == Part.Instance;
        if (!Stage(call, [.. before, .. lines], M + ".Instance", drop))
            return;
        foreach (var (statement, updates) in pending)
            plan.Lines(statement, updates);
        var kind = texts ? "text" : "value";
        bool moved = lines.Count > 0 || editedInstance;
        plan.Move(
            call,
            moved ? $"{call.Member} now sets each {kind} on {target}, and the step saves the keys that changed." : "",
            moved
                || call.Target != null
                || plan.Async && call.Result.Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax
        );
    }

    private static string? ModelPath(IOperation value)
    {
        var names = new Stack<string>();
        var current = Strip(value);
        while (
            current is IMemberReferenceOperation { Instance: { } instance } member
            && member is IFieldReferenceOperation or IPropertyReferenceOperation
        )
        {
            names.Push(member.Member.Name);
            current = Strip(instance);
        }
        return current is ILocalReferenceOperation or IParameterReferenceOperation ? string.Join(".", names) : null;
    }

    private (List<(IOperation, IOperation)>? Items, LocalDeclarationStatementSyntax? Declaration) Literal(
        IOperation value,
        bool wrapped
    )
    {
        LocalDeclarationStatementSyntax? declaration = null;
        if (value is ILocalReferenceOperation local)
        {
            if (
                plan.Body.Operations.OfType<ILocalReferenceOperation>().Count(r => Same(r.Local, local.Local)) != 1
                || Elements.Values(plan.Body, local.Local).ToList() is not [var init]
                || init.Syntax.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>()
                    is not { Declaration.Variables.Count: 1 } statement
            )
                return default;
            declaration = statement;
            value = init;
        }
        if (wrapped)
        {
            if (
                Strip(value)
                is not IObjectCreationOperation { Initializer.Initializers: [ISimpleAssignmentOperation assignment] }
            )
                return default;
            value = assignment.Value;
        }
        if (Strip(value) is not IObjectCreationOperation { Arguments.Length: 0 } creation)
            return default;
        var pairs = new List<(IOperation, IOperation)>();
        foreach (var item in creation.Initializer?.Initializers ?? [])
        {
            switch (item)
            {
                case IInvocationOperation { TargetMethod.Name: "Add", Arguments: [var a, var b] }:
                    pairs.Add((a.Value, b.Value));
                    break;
                case ISimpleAssignmentOperation
                {
                    Target: IPropertyReferenceOperation { Arguments: [var key] },
                    Value: var val
                }:
                    pairs.Add((key.Value, val));
                    break;
                default:
                    return default;
            }
        }
        if (
            declaration != null
            && pairs.Any(pair => !pair.Item1.ConstantValue.HasValue || !pair.Item2.ConstantValue.HasValue)
        )
            return default;
        return (pairs, declaration);
    }

    private bool IsValues(IOperation? op) =>
        op is IPropertyReferenceOperation { Property.Name: "DataValues" } p && identity.Of(p.Instance) == Part.Instance;

    private bool InstanceEdits(
        Storage call,
        Dictionary<StatementSyntax, string[]> edits,
        Func<IOperation, IOperation, string[]?> entry
    )
    {
        bool Unknown()
        {
            Leave(call, "it sends instance.DataValues, whose changes the upgrade could not follow");
            return false;
        }

        bool changed = false;
        foreach (var reference in plan.Body.Operations.OfType<IPropertyReferenceOperation>().Where(IsValues))
        {
            if (reference.Syntax.SpanStart >= call.Node.SpanStart)
            {
                var target = reference.Parent is IPropertyReferenceOperation { Property.IsIndexer: true } indexer
                    ? indexer
                    : reference;
                if (
                    target.Parent is IAssignmentOperation write && write.Target == target
                    || target.Parent is IIncrementOrDecrementOperation
                    || target.Parent
                        is IInvocationOperation
                        {
                            TargetMethod.Name: "Add"
                                or "AddRange"
                                or "Clear"
                                or "Remove"
                                or "RemoveAll"
                                or "Insert"
                                or "RemoveAt"
                        } method
                        && method.Instance == target
                )
                    plan.Manual(
                        reference.Syntax,
                        "v9 also saves this later change to instance.DataValues. Keep local changes in a separate dictionary.",
                        onMove: true
                    );
                continue;
            }
            var statement = reference.Syntax.FirstAncestorOrSelf<StatementSyntax>() as ExpressionStatementSyntax;
            string[]? replacement;
            switch (reference.Parent)
            {
                case IPropertyReferenceOperation
                {
                    Property.IsIndexer: true,
                    Arguments: [var key],
                    Parent: ISimpleAssignmentOperation assignment
                } index when assignment.Target == index && statement != null:
                    replacement = entry(key.Value, assignment.Value);
                    break;
                case IInvocationOperation { TargetMethod.Name: "Add", Arguments: [var key, var value] } add
                    when add.Instance == reference && statement != null:
                    replacement = entry(key.Value, value.Value);
                    break;
                case IInvocationOperation { TargetMethod.Name: "Remove", Arguments: [var key] } remove
                    when remove.Instance == reference && statement != null:
                    replacement = [$"{M}.Instance.DataValues?.Remove({plan.Keep(key.Value.Syntax)});"];
                    break;
                case IAssignmentOperation init when init.Target == reference && statement != null:
                    edits[statement] = [];
                    continue;
                case IPropertyReferenceOperation { Property.IsIndexer: true }:
                case IInvocationOperation { TargetMethod.Name: "ContainsKey" or "TryGetValue" or "GetValueOrDefault" }:
                    continue;
                default:
                    return Unknown();
            }
            if (replacement == null)
                return false;
            changed = true;
            edits[statement] = replacement;
        }
        return changed || Unknown();
    }
}
