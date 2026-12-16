using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks.Identity;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed partial class Operations
{
    private bool Stage(Storage call, List<string> statements, string? result = null, bool discardAssignment = false)
    {
        if (
            call.Statement is { } statement
            && (call.Discarded || discardAssignment && call.Result.Parent is AssignmentExpressionSyntax)
        )
            plan.Lines(statement, [.. statements]);
        else if (
            result != null
            && call.Statement is LocalDeclarationStatementSyntax local
            && call.Target is ILocalSymbol target
        )
            plan.Lines(local, [.. statements, $"{local.Declaration.Type} {target.Name} = {result};"]);
        else if (
            call.Result.Parent is ArrowExpressionClauseSyntax or ReturnStatementSyntax
            && plan.Body.Declaration is MethodDeclarationSyntax method
            && !call.Nested
        )
        {
            bool plain = plan.Method.ReturnType.ToDisplayString() == "System.Threading.Tasks.Task";
            if (!plan.Async && plain)
                statements.Add($"return {plan.Type("System.Threading.Tasks.Task", call.Node)}.CompletedTask;");
            else if (plan.Async && !plain && result != null)
                statements.Add($"return {result};");
            else if (!plan.Async || !plain)
            {
                Leave(call, $"it uses what {call.Name} returned");
                return false;
            }
            if (call.Statement is ReturnStatementSyntax returned)
                plan.Lines(returned, [.. statements]);
            else
                plan.Replace(
                    method,
                    current =>
                        MethodBody.Block(
                            (MethodDeclarationSyntax)current,
                            plan.Statements(method, statements.Select(line => SyntaxFactory.ParseStatement(line))),
                            plan.Ending
                        )
                );
        }
        else
        {
            Leave(call, $"it uses what {call.Name} returned");
            return false;
        }
        return true;
    }

    private void Reload(Storage call)
    {
        var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        bool AddedBefore(IMethodSymbol method, int position, bool ascend)
        {
            if (!visited.Add(method))
                return false;
            if (plans.GetValueOrDefault(method)?.Calls.Any(c => c.Add && c.Node.SpanStart < position) == true)
                return true;
            return graph
                    .Calls(method)
                    .Any(e => e.Call.Syntax.SpanStart < position && AddedBefore(e.To, int.MaxValue, false))
                || ascend && graph.Callers(method).Any(e => AddedBefore(e.From.Method, e.Call.Syntax.SpanStart, true));
        }
        if (AddedBefore(plan.Method, call.Node.SpanStart, true))
        {
            plan.Manual(
                call.Node,
                $"{call.Member} re-reads the instance to find an element added before it; the element exists only after the step is saved. Use what the hook added instead of reading it back."
            );
            return;
        }
        if (
            call.Result.Parent is AssignmentExpressionSyntax assignment
            && call.Statement is { } statement
            && identity.Of(plan.File.Semantics?.GetOperation(assignment.Left)) == Part.Instance
        )
        {
            plan.Lines(statement);
            plan.Move(call, $"removed {call.Member}: {M}.Instance is the instance the transition changes.");
        }
        else if (!call.Discarded)
        {
            plan.Expression(call.Result, M + ".Instance");
            plan.Move(call, $"{call.Member} now reads {M}.Instance.");
        }
    }

    private void ReadBytes(Storage call)
    {
        if (call.Id(plan) is not { } id || call.Result is not AwaitExpressionSyntax)
        {
            plan.Warn(
                call.Node,
                $"{call.Member} still reads Storage directly in {EntryName}: the upgrade rewrites only awaited reads of an element it recognizes. The read works while the process is transitioning, but it does not see what the step changed before it."
            );
            return;
        }
        string bytes = $"(await {M}.GetBinaryData({id})).ToArray()";
        if (call.Name != "GetDataBytes")
            bytes = $"new {plan.Type("System.IO.MemoryStream", call.Node)}({bytes})";
        plan.Expression(call.Result, bytes);
        plan.Move(call, $"{call.Member} now reads the bytes with {M}.GetBinaryData.");
    }

    private const string Locks =
        "v9 no longer locks a task's data when the task ends; the data type's taskIds decide where its data can change.";

    private void Add(Storage call)
    {
        var type = call.Arg("dataType", "dataTypeId", "dataTypeString");
        if (type == null || call.Statement is not { } statement || !call.Discarded && call.Target is not ILocalSymbol)
        {
            Leave(call, $"it uses the DataElement that {call.Name} returned");
            return;
        }
        bool binary = call.Name == "InsertBinaryData";
        var edits = new List<StatementSyntax>();
        var properties = new List<string>();
        var updates = new List<Storage>();
        if (call.Target is ILocalSymbol local)
        {
            foreach (
                var use in plan
                    .Body.Operations.OfType<ILocalReferenceOperation>()
                    .Where(r => Same(r.Local, local) && !r.IsDeclaration)
            )
            {
                if (use.Parent is IPropertyReferenceOperation property)
                {
                    if (property.Property.Name == "Id")
                    {
                        plan.Manual(
                            call.Node,
                            $"uses the id of the {type} element added here, at line {CSharpFile.Line(use.Syntax)}; the mutator gets that id from Storage only when the step is saved. Store the reference after the step (for example in the next task's start hook) or keep this code outside the process transition."
                        );
                        return;
                    }
                    if (
                        property.Parent is ISimpleAssignmentOperation assignment
                        && assignment.Target == property
                        && assignment.Syntax.Parent is ExpressionStatementSyntax set
                    )
                    {
                        properties.Add(property.Property.Name);
                        edits.Add(set);
                        continue;
                    }
                }
                if (use.Parent is IArgumentOperation { Parent: IInvocationOperation invocation })
                {
                    if (plan.Calls.FirstOrDefault(c => c.Operation == invocation) is { } other && Added(other) == call)
                    {
                        if (other.Name == "Update")
                        {
                            updates.Add(other);
                            continue;
                        }
                        if (other.FormWrite && Repeats(other, call))
                            continue;
                    }
                    if (
                        invocation.TargetMethod.Name == "Add"
                        && invocation.Instance is IPropertyReferenceOperation { Property.Name: "Data" } data
                        && identity.Of(data.Instance) == Part.Instance
                        && invocation.Syntax.Parent is ExpressionStatementSyntax add
                    )
                    {
                        edits.Add(add);
                        continue;
                    }
                }
                Leave(call, $"it uses the DataElement that {call.Name} returned");
                return;
            }
        }
        if (properties.Count > 0 && updates.Count != 1 || updates.Count > 1)
        {
            Leave(call, $"it changes the DataElement that {call.Name} returned without one Update to save it");
            return;
        }
        if (properties.Any(p => p != "Locked"))
        {
            string advice = binary ? "AddBinaryDataElement accepts metadata when creating the element" : "";
            var unsupported = properties.Where(p => p != "Locked" && (!binary || p != "Metadata")).Distinct().ToArray();
            if (unsupported.Length > 0)
                advice +=
                    (binary ? ". Setting " : "setting ") + Bindings.Join(unsupported) + " " + Guidance.PlannedSupport;
            Leave(call, advice);
            return;
        }
        if (binary)
        {
            if (
                call.Value("stream") is not { } stream
                || call.Arg("stream") is not { } expression
                || call.Arg("contentType") is not { } content
                || call.Arg("filename") is not { } file
            )
            {
                Leave(call, "the upgrade did not recognize its arguments");
                return;
            }
            var lines = new List<string>();
            string bytes;
            while (stream is IConversionOperation conversion)
                stream = conversion.Operand;
            if (stream.Type?.ToDisplayString() == "System.IO.MemoryStream")
                bytes = stream is IObjectCreationOperation { Arguments: [{ Value.Type: IArrayTypeSymbol } arg] }
                    ? plan.Keep(arg.Value.Syntax)
                    : $"{plan.Receiver(expression)}.ToArray()";
            else
            {
                if (!plan.Async)
                {
                    Leave(call, "the method is not async, so the stream cannot be read into bytes there");
                    return;
                }
                var buffer = plan.Fresh(
                    (stream.Syntax is IdentifierNameSyntax name ? name.Identifier.ValueText : "stream") + "Buffer"
                );
                lines.Add($"using var {buffer} = new {plan.Type("System.IO.MemoryStream", call.Node)}();");
                lines.Add($"await {plan.Receiver(expression)}.CopyToAsync({buffer});");
                bytes = buffer + ".ToArray()";
            }
            var generated = call.Arg("generatedFromTask") is { } task ? ", " + plan.Keep(task) : "";
            lines.Add(
                $"{M}.AddBinaryDataElement({plan.Keep(type)}, {plan.Keep(content)}, {plan.Keep(file)}, {bytes}{generated});"
            );
            plan.Lines(statement, [.. lines]);
            plan.Move(call, $"{call.Member} now adds the element with {M}.AddBinaryDataElement.");
        }
        else
        {
            var data = call.Value("dataToSerialize");
            if (data == null)
            {
                Leave(call, "the upgrade did not recognize its arguments");
                return;
            }
            var repeated = plan.Calls.Where(w => w.FormWrite && Added(w) == call && Repeats(w, call)).ToList();
            var loop = call
                .Node.Ancestors()
                .FirstOrDefault(n =>
                    n is CommonForEachStatementSyntax or WhileStatementSyntax or ForStatementSyntax or DoStatementSyntax
                );
            if (
                Symbol(data) is not ILocalSymbol model
                || plan.Body.Operations.OfType<ILocalReferenceOperation>()
                    .Any(r =>
                        Same(r.Local, model)
                        && (
                            r.Syntax.SpanStart > call.Node.Span.End
                            || loop?.Span.Contains(r.Syntax.Span) == true && !call.Node.Span.Contains(r.Syntax.Span)
                        )
                        && !repeated.Any(w => w.Node.Span.Contains(r.Syntax.Span))
                    )
            )
            {
                plan.Manual(
                    call.Node,
                    $"v8 stored {data.Syntax} as it was at this call; the mutator saves it as it is when the step ends, and {data.Syntax} changes after this line. Add a copy if later changes must not reach {type}."
                );
                return;
            }
            plan.Lines(statement, $"{M}.AddFormDataElement({plan.Keep(type)}, {plan.Keep(data.Syntax)});");
            plan.Move(
                call,
                $"{call.Member} now adds the form with {M}.AddFormDataElement; the transition saves {data.Syntax} as it is when the step ends."
            );
            foreach (var write in repeated)
                if (write.Statement is { } remove)
                {
                    _redundant.Add(write);
                    plan.Lines(remove);
                    plan.Warn(
                        write.Node,
                        $"removed {write.Member} of the form added at line {CSharpFile.Line(call.Node)}: the mutator saves the added object as it is when the step ends.",
                        onMove: true
                    );
                }
        }
        foreach (var edit in edits)
        {
            plan.Lines(edit);
            if (edit is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax })
                plan.Warn(edit, $"dropped Locked = true on the new {type} element: {Locks}", onMove: true);
        }
        foreach (var update in updates)
            if (update.Statement is { } line)
            {
                plan.Lines(line);
                _redundant.Add(update);
            }
    }

    private void Delete(Storage call)
    {
        if (call.Name == "DeleteData" && call.Value("delay")?.ConstantValue.Value is not false)
        {
            Leave(call, "delayed deletion " + Guidance.PlannedSupport);
            return;
        }
        if (Added(call) != null || call.Id(plan) is not { } id)
        {
            Leave(call, "the upgrade did not recognize the element it deletes");
            return;
        }
        if (!Stage(call, [$"{M}.RemoveDataElement({id});"]))
            return;
        var check = binding.CheckDelete(plan, call)
            ? " Check the deleted element's task binding. The upgrade could not identify its data type, and Storage refuses the save if the current task does not allow the deletion."
            : "";
        plan.Move(call, $"{call.Member} now removes the element with {M}.RemoveDataElement.{check}");
        if (call.Statement is not { } statement)
            return;
        var loop = statement.FirstAncestorOrSelf<CommonForEachStatementSyntax>();
        var element = Symbol(call.Element(plan.Body));
        var removed = new HashSet<StatementSyntax>();
        foreach (var edit in plan.Body.Operations.OfType<IInvocationOperation>())
        {
            if (
                edit.TargetMethod.Name is not ("Remove" or "RemoveAll")
                || edit.Instance is not IPropertyReferenceOperation { Property.Name: "Data" } data
                || identity.Of(data.Instance) != Part.Instance
                || edit.Syntax.Parent is not ExpressionStatementSyntax line
                || line.SpanStart < statement.Span.End
                || line.Parent != statement.Parent
                    && (loop == null || line.Parent != loop.Parent && !loop.Span.Contains(line.Span))
            )
                continue;
            if (edit.TargetMethod.Name == "RemoveAll")
                plan.Manual(
                    line,
                    "Check this RemoveAll predicate. RemoveDataElement stages only the deleted element. Use a separate list for local filtering.",
                    onMove: true
                );
            else if (element != null && Same(element, Symbol(Argument(edit, 0))))
            {
                removed.Add(line);
                plan.Lines(line);
                plan.Warn(line, $"removed {line}: {M}.RemoveDataElement removes the element.", onMove: true);
            }
        }
        int after = loop?.Span.End ?? statement.Span.End;
        if (
            plan
                .Body.Operations.OfType<IPropertyReferenceOperation>()
                .Any(p =>
                    p.Property.Name == "Data"
                    && p.Syntax.SpanStart > after
                    && identity.Of(p.Instance) == Part.Instance
                    && !removed.Any(line => line.Span.Contains(p.Syntax.Span))
                )
        )
            plan.Warn(call.Node, "the element stays in instance.Data until the step is saved.", onMove: true);
    }

    private bool NoChange(Storage call)
    {
        if (call.Name != "Update" || Symbol(call.Element(plan.Body)) is not { } element)
            return false;
        if (element is not (ILocalSymbol or IParameterSymbol))
            return false;
        var value = Elements
            .Values(plan.Body, element)
            .Where(v => v.Syntax.Span.End < call.Node.SpanStart)
            .MaxBy(v => v.Syntax.Span.End);
        if (value == null || Strip(value) is not IInvocationOperation invocation || Storage.Read(invocation) == null)
            return false;

        foreach (var use in plan.Body.Operations)
        {
            if (
                use.Syntax.SpanStart < value.Syntax.Span.End
                || use.Syntax.SpanStart >= call.Node.SpanStart
                || use is not (ILocalReferenceOperation or IParameterReferenceOperation)
                || !Same(Symbol(use), element)
            )
                continue;
            var holder = Consumer(use);
            switch (holder.Parent)
            {
                case IPropertyReferenceOperation property when property.Instance == holder:
                    if (
                        property.Property.Name
                        is "Tags"
                            or "Metadata"
                            or "UserDefinedMetadata"
                            or "Refs"
                            or "DeleteStatus"
                            or "References"
                    )
                        return false;
                    break;
                case ISimpleAssignmentOperation assignment when assignment.Target == holder:
                case IIsPatternOperation
                or IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals }:
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    private void Metadata(Storage call)
    {
        if (call.Name == "Update")
        {
            if (!NoChange(call))
            {
                Leave(call, Guidance.MetadataUpdate);
                return;
            }
            if (Stage(call, [], null, Same(Symbol(call.Element(plan.Body)), call.Target)))
                plan.Move(call, $"removed {call.Member}: nothing it sends changed since the element was read.", false);
            return;
        }
        if (
            call.Name == "UnlockDataElement"
            && !plan.Calls.Any(c => c.Node.SpanStart > call.Node.SpanStart && ElementWrite(c) && SameId(c, call))
        )
        {
            plan.Manual(
                call.Node,
                $"unlocks {call.Arg("dataGuid", "dataId", "dataElementId")} so that a later task can change it. Bind the data type to that task with taskIds in applicationmetadata.json instead."
            );
            return;
        }
        string? result = call.Id(plan) is { } id ? $"{M}.GetDataElement({id})" : null;
        var type = call.Target switch
        {
            ILocalSymbol local => local.Type,
            IParameterSymbol parameter => parameter.Type,
            IFieldSymbol field => field.Type,
            IPropertySymbol property => property.Type,
            _ => null,
        };
        if (Stage(call, [], result, type?.ToDisplayString() == "Altinn.Platform.Storage.Interface.Models.DataElement"))
            plan.Move(call, $"removed {call.Member}: {Locks}", result != null);
    }
}
