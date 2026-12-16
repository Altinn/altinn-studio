using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal enum Part
{
    Unknown,
    Foreign,
    Instance,
    Context,
    Mutator,
    Owner,
    PartyText,
    Party,
    Id,
    Split,
    GuidText,
    Guid,
    Identifier,
    Elements,
    Element,
    Tuple,
}

internal sealed class Identity
{
    private sealed record Origin(Part Kind, Origin[]? Items = null)
    {
        public Origin Select(Part required, Part result) => Kind == required ? new(result) : Unknown;

        public Origin Item(int index) => Items != null && index >= 0 && index < Items.Length ? Items[index] : Unknown;
    }

    private static readonly Origin Unknown = new(Part.Unknown);
    private static readonly Origin Other = new(Part.Foreign);
    private readonly Transition _graph;
    private readonly Dictionary<ISymbol, List<Func<Origin>>> _inputs = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, Origin> _active = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, Origin> _arguments = new(SymbolEqualityComparer.Default);

    public Identity(Transition graph)
    {
        _graph = graph;
        foreach (var body in graph.Bodies.Values)
        {
            foreach (var op in body.Operations)
                Index(op, body);
        }
    }

    public static IOperation? Strip(IOperation? op) =>
        op switch
        {
            IConversionOperation c => Strip(c.Operand),
            IParenthesizedOperation p => Strip(p.Operand),
            IArgumentOperation a => Strip(a.Value),
            IAwaitOperation a => Strip(a.Operation),
            IDeclarationExpressionOperation d => Strip(d.Expression),
            IPropertyReferenceOperation { Property.Name: "Result", Instance: { } task }
                when task.Type?.OriginalDefinition.ToDisplayString() == "System.Threading.Tasks.Task<TResult>" => Strip(
                task
            ),
            _ => op,
        };

    public static ISymbol? Symbol(IOperation? op) =>
        Strip(op) switch
        {
            ILocalReferenceOperation l => l.Local,
            IParameterReferenceOperation p => p.Parameter.OriginalDefinition,
            IFieldReferenceOperation f => f.Field.OriginalDefinition,
            _ => null,
        };

    private void Index(IOperation op, Body body)
    {
        void Record(ISymbol key, Func<Origin> value)
        {
            if (!_inputs.TryGetValue(key, out var list))
                _inputs[key] = list = [];
            list.Add(value);
        }
        void Assign(IOperation destination, Func<Origin> value)
        {
            if (Strip(destination) is ITupleOperation tuple)
            {
                foreach (var (item, index) in tuple.Elements.Select((x, i) => (x, i)))
                    Assign(item, () => value().Item(index));
            }
            else if (Symbol(destination) is { } symbol)
            {
                if (
                    symbol is IFieldSymbol field
                    && (
                        body.Method.MethodKind != MethodKind.Constructor
                        || !Same(field.ContainingType, body.Method.ContainingType)
                    )
                )
                    Record(symbol, () => Unknown);
                else
                    Record(symbol, value);
            }
        }
        switch (op)
        {
            case IVariableDeclaratorOperation { Initializer: { } initializer } variable:
                Record(variable.Symbol, () => Read(initializer.Value));
                break;
            case IAssignmentOperation assignment
                when op is ISimpleAssignmentOperation or IDeconstructionAssignmentOperation:
                Assign(assignment.Target, () => Read(assignment.Value));
                break;
            case IAssignmentOperation other:
                Assign(other.Target, () => Unknown);
                break;
            case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } arg:
                Assign(
                    arg.Value,
                    () =>
                        arg.Parent is IInvocationOperation { TargetMethod.Name: "TryParse" } parse
                            ? Parse(parse)
                            : Unknown
                );
                break;
            case IForEachLoopOperation loop:
                foreach (var local in loop.Locals)
                    Record(local, () => Read(loop.Collection).Select(Part.Elements, Part.Element));
                break;
            case IDeclarationPatternOperation { DeclaredSymbol: { } symbol }:
                Record(symbol, () => Unknown);
                break;
        }
    }

    public Part Of(IOperation? operation) => Read(operation).Kind;

    public (Part Kind, SyntaxNode? Argument) Target(Storage call)
    {
        SyntaxNode? unknown = null;
        bool found = false;
        foreach (var a in call.Operation.Arguments)
        {
            var expected = (a.Parameter?.Type.OriginalDefinition.ToDisplayString(), a.Parameter?.Name) switch
            {
                ("Altinn.Platform.Storage.Interface.Models.Instance", _) => Part.Instance,
                (Identifier, _) => Part.Identifier,
                ("string", "instanceId") => Part.Id,
                ("System.Guid", "instanceGuid" or "instanceId") => Part.Guid,
                ("int", "partyId" or "instanceOwnerPartyId") => Part.Party,
                _ => Part.Unknown,
            };
            if (expected == Part.Unknown)
                continue;
            found = true;
            var actual = Of(a.Value);
            if (actual == Part.Foreign)
                return (Part.Foreign, a.Value.Syntax);
            if (actual != expected)
                unknown ??= a.Value.Syntax;
        }
        return (found && unknown == null ? Part.Instance : Part.Unknown, unknown);
    }

    private static Origin Consensus(IEnumerable<Origin> origins)
    {
        Origin? first = null;
        foreach (var value in origins)
        {
            first ??= value;
            if (value.Kind == Part.Unknown || first != value)
                return Unknown;
        }
        return first ?? Unknown;
    }

    private Origin Variable(ISymbol symbol)
    {
        if (_arguments.TryGetValue(symbol, out var argument))
            return argument;
        if (!_active.TryAdd(symbol, Unknown))
            return _active[symbol];
        try
        {
            var assignments = _inputs.GetValueOrDefault(symbol) ?? [];
            if (symbol is not IParameterSymbol p || p.ContainingSymbol is not IMethodSymbol method)
                return Consensus(assignments.Select(get => get()));
            Origin initial;
            if (_graph.Entries.FirstOrDefault(e => Same(e.Input, p)) is { } entry)
                initial = new(entry.Service ? Part.Context : Part.Instance);
            else
            {
                if (method.MethodKind == MethodKind.Constructor)
                {
                    if (
                        assignments.Count != 0
                        || _graph.BaseConstructors.Contains(method)
                        || _graph.Callers(method).Any(e => e.Call is not IObjectCreationOperation)
                        || method.ContainingType.DeclaringSyntaxReferences.Any(r =>
                            r.GetSyntax()
                                is TypeDeclarationSyntax { BaseList.Types: [PrimaryConstructorBaseTypeSyntax, ..] }
                        )
                    )
                        return Unknown;
                }
                else if (!_graph.Exclusive.Contains(method.OriginalDefinition))
                    return Unknown;
                initial = Consensus(_graph.Callers(method).Select(e => Read(Argument(e.Call, p.Ordinal))));
            }
            _active[symbol] = initial;
            return Consensus(assignments.Select(get => get()).Prepend(initial));
        }
        finally
        {
            _active.Remove(symbol);
        }
    }

    public static IOperation? Argument(IOperation operation, int index) =>
        operation
            .ChildOperations.OfType<IArgumentOperation>()
            .FirstOrDefault(a => a.Parameter?.Ordinal == index)
            ?.Value;

    private Origin Read(IOperation? operation)
    {
        var op = Strip(operation);
        if (op == null)
            return Unknown;
        if (
            op.ConstantValue.Value != null
            || op is IFieldReferenceOperation { Field.Name: "Empty" } empty
                && empty.Field.ContainingType.ToDisplayString() == "System.Guid"
        )
            return Other;
        switch (op)
        {
            case IConditionalAccessOperation conditional:
                return Read(conditional.WhenNotNull);
            // The receiver is that of the access whose WhenNotNull holds it. In a?.B?.C, the access that holds .B as
            // its receiver is not the one .B belongs to.
            case IConditionalAccessInstanceOperation:
                for (IOperation? child = op, parent = op.Parent; parent != null; child = parent, parent = parent.Parent)
                    if (parent is IConditionalAccessOperation access && ReferenceEquals(access.WhenNotNull, child))
                        return Read(access.Operation);
                break;
            case ITupleOperation tuple:
                return new(Part.Tuple, tuple.Elements.Select(Read).ToArray());
            case IFieldReferenceOperation field when field.Field.ContainingType.IsTupleType:
                return Read(field.Instance).Item(field.Field.ContainingType.TupleElements.IndexOf(field.Field));
            // The first parameter of a lambda is an element of what the call the lambda is passed to goes through.
            // That call is outside the lambda, not one in its body.
            case IParameterReferenceOperation
            {
                Parameter:
                { Ordinal: 0, ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } lambda }
            }:
                var function = op.Parent;
                while (function != null && !(function is IAnonymousFunctionOperation f && Same(f.Symbol, lambda)))
                    function = function.Parent;
                for (var parent = function?.Parent; parent != null; parent = parent.Parent)
                    if (parent is IInvocationOperation invocation)
                        return Read(invocation.Instance ?? Argument(invocation, 0)).Select(Part.Elements, Part.Element);
                break;
            case IPropertyReferenceOperation property:
                var owner = Read(property.Instance);
                if (owner.Kind == Part.Foreign)
                    return Other;
                return new(
                    (owner.Kind, property.Property.Name) switch
                    {
                        (Part.Context, "InstanceDataMutator") => Part.Mutator,
                        (Part.Mutator, "Instance") => Part.Instance,
                        (Part.Instance, "Id") => Part.Id,
                        (Part.Instance, "InstanceOwner") => Part.Owner,
                        (Part.Owner, "PartyId") => Part.PartyText,
                        (Part.Instance, "Data") => Part.Elements,
                        (Part.Elements, "this[]") => Part.Element,
                        (Part.Element, "InstanceGuid") => Part.GuidText,
                        (Part.Identifier, "InstanceOwnerPartyId") => Part.Party,
                        (Part.Identifier, "InstanceGuid") => Part.Guid,
                        _ => Part.Unknown,
                    }
                );
            case IArrayElementReferenceOperation array when array.Indices is [var index]:
                var source = Read(array.ArrayReference);
                if (source.Kind == Part.Elements)
                    return new(Part.Element);
                if (source.Kind == Part.Split)
                    return new(
                        index.ConstantValue.Value switch
                        {
                            0 => Part.PartyText,
                            1 => Part.GuidText,
                            _ => Part.Unknown,
                        }
                    );
                break;
            case IObjectCreationOperation creation:
                var type = creation.Type?.ToDisplayString();
                if (type == "System.Guid")
                    return Read(Argument(creation, 0)).Select(Part.GuidText, Part.Guid);
                if (type == Identifier)
                {
                    var parts = creation.Arguments.Select(a => Of(a.Value)).ToList();
                    if (parts is [Part.Instance or Part.Id] or [Part.Party, Part.Guid])
                        return new(Part.Identifier);
                }
                break;
            case IInvocationOperation call:
                return Invoke(call);
            default:
                if (Symbol(op) is { } symbol)
                    return Variable(symbol);
                break;
        }
        return Unknown;
    }

    private Origin Parse(IInvocationOperation call)
    {
        var input = Read(Argument(call, 0));
        return call.TargetMethod.ContainingType.ToDisplayString() switch
        {
            "System.Guid" => input.Select(Part.GuidText, Part.Guid),
            "int" or "System.Convert" => input.Select(Part.PartyText, Part.Party),
            _ => Unknown,
        };
    }

    private Origin Invoke(IInvocationOperation call)
    {
        var method = call.TargetMethod.OriginalDefinition;
        var owner = method.ContainingType.ToDisplayString();
        if (method.Name is "Parse" or "ToInt32")
            return Parse(call);
        if (Storage.Read(call) is { Client: "IInstanceClient" } storage)
        {
            if (storage.Name is "CreateInstance" or "GetInstances")
                return Other;
            if (
                storage.Name
                is "GetInstance"
                    or "UpdateDataValues"
                    or "UpdateDataValue"
                    or "UpdatePresentationTexts"
                    or "UpdateSubstatus"
                    or "UpdateReadStatus"
                    or "AddCompleteConfirmation"
            )
            {
                var target = Target(storage);
                if (
                    target.Kind == Part.Foreign
                    && call.Arguments.Any(a =>
                        a.Parameter?.Name is "instanceGuid" or "instanceId" or "partyId" or "instanceOwnerPartyId"
                        && Of(a.Value) != Part.Foreign
                    )
                )
                    return Unknown;
                return new(target.Kind);
            }
        }
        var first = Argument(call, 0);
        var source = Read(call.Instance ?? first);
        if (
            method.Name == "Split"
            && owner == "string"
            && (
                first?.ConstantValue.Value is '/' or "/"
                || first is IArrayCreationOperation { Initializer.ElementValues: [{ ConstantValue.Value: '/' or "/" }] }
            )
        )
            return source.Select(Part.Id, Part.Split);
        if (owner == Identifier && method.Name is "GetInstanceId" or "ToString")
            return source.Select(Part.Identifier, Part.Id);
        if (
            owner == "System.Linq.Enumerable"
            || method.ContainingType.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.List<T>"
        )
        {
            if (
                method.Name
                is "First"
                    or "FirstOrDefault"
                    or "Last"
                    or "LastOrDefault"
                    or "Single"
                    or "SingleOrDefault"
                    or "ElementAt"
                    or "ElementAtOrDefault"
                    or "Find"
                    or "FindLast"
            )
                return source.Select(Part.Elements, Part.Element);
            if (
                method.Name
                is "Where"
                    or "OrderBy"
                    or "OrderByDescending"
                    or "ThenBy"
                    or "ThenByDescending"
                    or "ToList"
                    or "ToArray"
                    or "AsEnumerable"
                    or "Skip"
                    or "Take"
                    or "Reverse"
                    or "Distinct"
                    or "FindAll"
                    or "Concat"
            )
                return source.Select(Part.Elements, Part.Elements);
        }
        if (Packages.PartOf(method) is { } part)
            return source.Select(Part.Instance, part);
        if (
            _arguments.Count != 0
            || !_graph.Bodies.TryGetValue(method, out var helper)
            || !_active.TryAdd(method, Unknown)
        )
            return Unknown;
        try
        {
            if (method.Parameters.Any(p => _inputs.ContainsKey(p)))
                return Unknown;
            var values = method.Parameters.Select(p => Read(Argument(call, p.Ordinal))).ToList();
            foreach (var p in method.Parameters)
                _arguments[p] = values[p.Ordinal];
            return Consensus(
                helper
                    .Code.DescendantsAndSelf()
                    .OfType<IReturnOperation>()
                    .Where(r =>
                        !r
                            .Syntax.Ancestors()
                            .Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                    )
                    .Select(r => Read(r.ReturnedValue))
            );
        }
        finally
        {
            _active.Remove(method);
            _arguments.Clear();
        }
    }
}
