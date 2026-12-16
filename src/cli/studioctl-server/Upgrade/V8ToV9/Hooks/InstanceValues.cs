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
        else if (Strip(call.Value("dataValues", "presentationTexts")) is { } argument)
        {
            bool wrapped = argument.Type?.Name is "DataValues" or "PresentationTexts";
            if (IsValues(argument))
            {
                if (!InstanceEdits(call, pending))
                    return;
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
                string source = argument.Syntax.ToString();
                if (wrapped)
                    source += texts ? ".Texts" : ".Values";
                lines.Add($"foreach (var ({key}, {value}) in {source}) {{ ({target} ??= new())[{key}] = {value}; }}");
                if (derived.Count > 0)
                    plan.Warn(
                        call.Node,
                        $"the keys set here are known only at run time; the save fails the step when one of them is a key that {dictionary} in applicationmetadata.json derives ({string.Join(", ", derived.Keys)})."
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
                return item.Syntax.ToString();
            var local = plan.Fresh(name);
            before.Add($"{type} {local} = {item.Syntax};");
            return local;
        }
        foreach (var (key, value) in pairs)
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
                    return;
                }
                plan.Warn(
                    call.Node,
                    $"dropped {id}: {dictionary} in applicationmetadata.json derives it from {path} already."
                );
                continue;
            }
            lines.Add($"({target} ??= new())[{Capture(key, "key", "string")}] = {Capture(value, "value", "string?")};");
        }
        bool drop =
            call.Result.Parent is AssignmentExpressionSyntax assignment
            && identity.Of(plan.File.Semantics?.GetOperation(assignment.Left)) == Part.Instance;
        if (!Stage(call, [.. before, .. lines], M + ".Instance", drop))
            return;
        foreach (var (statement, updates) in pending)
            plan.Lines(statement, updates);
        var kind = texts ? "text" : "value";
        bool moved = lines.Count > 0 || pending.Values.Any(items => items.Length > 0) || call.Target != null;
        plan.Move(
            call,
            moved ? $"{call.Member} now sets each {kind} on {target}, and the step saves the keys that changed." : "",
            moved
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

    private bool InstanceEdits(Storage call, Dictionary<StatementSyntax, string[]> edits)
    {
        var target = M + ".Instance.DataValues";
        foreach (var line in plan.Body.Operations.OfType<IExpressionStatementOperation>())
        {
            if (line.Syntax is not StatementSyntax statement)
                continue;
            string[] replacement;
            switch (line.Operation)
            {
                case ICoalesceAssignmentOperation init when IsValues(init.Target):
                    replacement = [];
                    break;
                case ISimpleAssignmentOperation
                {
                    Target: IPropertyReferenceOperation { Arguments: [var key] } index
                } assignment when IsValues(index.Instance):
                    if (key.Value.ConstantValue.Value is string id && config.Values.ContainsKey(id))
                    {
                        Leave(call, $"it changes a value derived by dataFields ({id})");
                        return false;
                    }
                    replacement = [$"({target} ??= new())[{key.Value.Syntax}] = {assignment.Value.Syntax};"];
                    break;
                case IInvocationOperation { TargetMethod.Name: "Add", Arguments: [var key, var value] } add
                    when IsValues(add.Instance):
                    replacement = [$"({target} ??= new())[{key.Value.Syntax}] = {value.Value.Syntax};"];
                    break;
                case IInvocationOperation { TargetMethod.Name: "Remove", Arguments: [var key] } remove
                    when IsValues(remove.Instance):
                    replacement = [$"{target}?.Remove({key.Value.Syntax});"];
                    break;
                default:
                    continue;
            }
            if (statement.SpanStart > call.Node.SpanStart)
                plan.Manual(
                    statement,
                    "v9 also saves this later change to instance.DataValues when the step succeeds."
                );
            else
                edits[statement] = replacement;
        }
        return true;
    }
}
