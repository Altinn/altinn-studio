using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>At process end there is no current task. v9 can delete a task's app-owned data itself after the handlers run.</summary>
internal sealed class DeleteAppOwnedDataAtProcessEnd : IMigration
{
    public string Id => "csharp.deleteAppOwnedDataAtProcessEnd";
    public string Name => "Process-end deletion of app-owned data";
    public string CleanMessage => "No process-end deletes can move to application metadata";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            if (run.Open(metadata) is not { } file)
                return;

            var opened = run.Open(code).ToDictionary(f => f.Path);
            var sources = opened.Values.Select(f => new CSharpSource(f.Path, f.Root, f.Semantics)).ToList();
            var candidates = Find(sources, "Altinn.App.Core.Features.IProcessEnd", "End")
                .Select(hook => (Hook: hook, Ids: Deletes(hook)))
                .Where(c => c.Ids.Count > 0)
                .ToList();
            var counts = candidates.SelectMany(c => c.Ids).CountBy(id => id).ToDictionary();
            var v8 = new V8ApplicationMetadataParser(file.Document);
            var v9 = new V9ApplicationMetadataParser(file.Document);
            var writer = new V9ApplicationMetadataWriter(file.Edit);
            var eligible = new Dictionary<string, (DataTypeEntry Entry, string Task)>();
            foreach (var (id, count) in counts)
            {
                if (
                    count == 1
                    && v8.FindDataType(id) is { } entry
                    && v8.TryParse(entry, out var before, out _)
                    && before.TaskId is { } task
                    && v9.TryParse(entry, out var after, out _)
                    && !v9.HasBothContributorLists(entry)
                    && (before.AllowedContributors ?? after.AllowedContributors) is ["app:owned"]
                    && v9.TryParseDeletion(entry, out var max, out var enabled, out _)
                    && max == 1
                    && enabled == false
                )
                    eligible.Add(id, (entry, task));
            }

            var matches = candidates.Where(c => c.Ids.All(eligible.ContainsKey)).ToList();
            // Removing two hooks together must not empty a namespace either.
            var removed = matches.Select(c => c.Hook.Type).ToHashSet(SymbolEqualityComparer.Default);
            matches.RemoveAll(c => c.Hook.Type.ContainingNamespace.GetMembers().All(removed.Contains));
            foreach (var (hook, ids) in matches)
            {
                foreach (var id in ids)
                {
                    var (entry, task) = eligible[id];
                    writer.SetAutoDeleteOnProcessEnd(entry, true);
                    run.Report(
                        Finding.Warning(
                            "csharp.hooks.autoDelete",
                            $"Set autoDeleteOnProcessEnd on data type {id} in {file.Path}: "
                                + $"v9 refuses the hook's delete at process end for a type bound to {task}, and deletes the "
                                + "data itself when the process has ended.",
                            [new Evidence(file.Path, entry.Range.Start.Line, id)]
                        )
                    );
                }
                var line = hook.Registration.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                run.Delete(opened[hook.File.Path]);
                run.Report(
                    Finding.Changed(
                        "csharp.hooks.removedDelete",
                        $"Deleted {hook.File.Path}, whose only work was {(ids.Count == 1 ? "that delete" : "those deletes")}, "
                            + $"and its registration in {hook.Services.Path}:{line}.",
                        [new Evidence(hook.File.Path), new Evidence(hook.Services.Path, line)]
                    )
                );
            }

            foreach (var group in matches.GroupBy(c => c.Hook.Services.Path))
            {
                var services = opened[group.Key];
                services.Replace(
                    UnusedPdfFormatters.WithoutLines(services.Root, [.. group.Select(c => c.Hook.Registration)])
                );
            }
        });
    }

    private static List<string> Deletes(RemovableHook hook)
    {
        if (hook.Method.Parameters is not [var instance, _])
            return [];
        var scope = new Scope();
        scope.Values.Add(instance, new(Kind.Instance));
        List<string> ids = [];
        return scope.Accept(hook.Body, hook, ids) ? ids : [];
    }

    private enum Kind
    {
        Instance,
        TypeId,
        Party,
        Identifier,
        InstanceGuid,
        Element,
        ElementGuid,
        AppIdentifier,
        Org,
        App,
    }

    private sealed record Value(Kind Kind, string? Id = null);

    // A helper has its own locals and parameters, but inherits the caller's proof that the element exists.
    private sealed class Scope
    {
        public Dictionary<ISymbol, Value> Values { get; } = new(SymbolEqualityComparer.Default);
        private string? _guard;

        public bool Accept(IOperation operation, RemovableHook? hook, List<string> ids)
        {
            switch (operation)
            {
                case IBlockOperation block:
                    return block.Operations.All(child => Accept(child, hook, ids));

                case IVariableDeclarationGroupOperation { Declarations: [{ Declarators: [var local] }] }:
                    return Read(local.Initializer?.Value) is { } value && Values.TryAdd(local.Symbol, value);

                case IConditionalOperation
                {
                    WhenFalse: null,
                    Condition: IBinaryOperation
                    {
                        OperatorKind: BinaryOperatorKind.NotEquals,
                        OperatorMethod: null,
                        LeftOperand: var left,
                        RightOperand: var right
                    }
                } branch:
                    if (
                        Unwrap(right) is not ILiteralOperation { ConstantValue: { HasValue: true, Value: null } }
                        || Unwrap(left) is not ILocalReferenceOperation reference
                        || Read(reference) is not { Kind: Kind.Element, Id: { } id }
                        || (_guard is not null && _guard != id)
                    )
                        return false;
                    var outer = _guard;
                    _guard = id;
                    var accepted = Accept(branch.WhenTrue, hook, ids);
                    _guard = outer;
                    return accepted;

                case IExpressionStatementOperation
                {
                    Operation: IAwaitOperation { Operation: IInvocationOperation call }
                }:
                    if (hook?.HelperBody is { } helper && Same(call.TargetMethod, hook.Helper))
                    {
                        var inner = new Scope { _guard = _guard };
                        foreach (var argument in call.Arguments)
                        {
                            if (
                                argument is not { ArgumentKind: ArgumentKind.Explicit, Parameter: { } parameter }
                                || Read(argument.Value) is not { } actual
                            )
                                return false;
                            inner.Values.Add(parameter, actual);
                        }
                        return inner.Accept(helper, null, ids);
                    }
                    if (_guard is null || !DeletesCurrentElement(call))
                        return false;
                    ids.Add(_guard);
                    return true;
                default:
                    return false;
            }
        }

        private bool DeletesCurrentElement(IInvocationOperation call) =>
            call.TargetMethod.Name is "DeleteData" or "DeleteBinaryData"
            && LibraryMember(call.TargetMethod, DataClient)
            && Dependency(call.Instance)
            && call.Arguments.Any(a => a.Parameter?.Name == "dataGuid")
            && call.Arguments.All(a =>
                a.Parameter?.Name switch
                {
                    "org" => Read(a.Value)?.Kind == Kind.Org,
                    "app" => Read(a.Value)?.Kind == Kind.App,
                    "instanceOwnerPartyId" => Read(a.Value)?.Kind == Kind.Party,
                    "instanceGuid" => Read(a.Value)?.Kind == Kind.InstanceGuid,
                    "dataGuid" => Read(a.Value) == new Value(Kind.ElementGuid, _guard),
                    "delay" => a.Value.ConstantValue is { HasValue: true, Value: false },
                    _ => a.ArgumentKind == ArgumentKind.DefaultValue,
                }
            );

        private static bool Dependency(IOperation? receiver) =>
            Unwrap(receiver)
                is IFieldReferenceOperation { Instance: IInstanceReferenceOperation }
                    or IParameterReferenceOperation
                    {
                        Parameter.ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor }
                    };

        private Value? Read(IOperation? expression)
        {
            switch (Unwrap(expression))
            {
                case { ConstantValue: { HasValue: true, Value: string text } }:
                    return new(Kind.TypeId, text);
                case ILocalReferenceOperation local:
                    return Values.GetValueOrDefault(local.Local);
                case IParameterReferenceOperation input:
                    return Values.GetValueOrDefault(input.Parameter);
                case IInvocationOperation { TargetMethod.Name: "FirstOrDefault" or "First" } first:
                    if (
                        Selection(first, first.TargetMethod.Name) is not var (source, filter)
                        || Read(source)?.Kind != Kind.Instance
                        || Read(filter) is not { Kind: Kind.TypeId, Id: { } id }
                        || (first.TargetMethod.Name == "First" && _guard != id)
                    )
                        return null;
                    return new(Kind.Element, id);
                case IInvocationOperation
                {
                    TargetMethod: { Name: "Parse", ContainingType.SpecialType: SpecialType.System_Int32 },
                    Arguments: [
                        {
                            Value: IPropertyReferenceOperation
                            {
                                Property.Name: "PartyId",
                                Instance: IPropertyReferenceOperation { Property.Name: "InstanceOwner" } owner
                            }
                        },
                    ]
                } when Read(owner.Instance)?.Kind == Kind.Instance:
                    return new(Kind.Party);
                case IObjectCreationOperation { Initializer: null, Constructor: { } ctor, Arguments: [var argument] }:
                    if (LibraryMember(ctor, Identifier) && Read(argument.Value)?.Kind == Kind.Instance)
                        return new(Kind.Identifier);
                    return ctor.ContainingType.ToDisplayString() == "System.Guid" ? GuidSource(argument.Value) : null;
                case IPropertyReferenceOperation
                {
                    Property.Name: "AppIdentifier",
                    Instance: IAwaitOperation
                    {
                        Operation: IInvocationOperation { TargetMethod.Name: "GetApplicationMetadata" } read
                    }
                }
                    when LibraryMember(read.TargetMethod, "Altinn.App.Core.Internal.App.IAppMetadata")
                        && Dependency(read.Instance)
                        && read.Arguments.All(a => a.ArgumentKind == ArgumentKind.DefaultValue):
                    return new(Kind.AppIdentifier);
                case IPropertyReferenceOperation property:
                    return (Read(property.Instance)?.Kind, property.Property.Name) switch
                    {
                        (Kind.Identifier, "InstanceGuid") => new(Kind.InstanceGuid),
                        (Kind.AppIdentifier, "Org") => new(Kind.Org),
                        (Kind.AppIdentifier, "App") => new(Kind.App),
                        _ => null,
                    };
                default:
                    return null;
            }
        }

        private Value? GuidSource(IOperation text)
        {
            if (
                Unwrap(text) is IPropertyReferenceOperation { Property.Name: "Id" } element
                && _guard is not null
                && Read(element.Instance) == new Value(Kind.Element, _guard)
            )
                return new(Kind.ElementGuid, _guard);

            if (
                Unwrap(text)
                    is IArrayElementReferenceOperation
                    {
                        Indices: [{ ConstantValue.Value: 1 }],
                        ArrayReference: IInvocationOperation
                        {
                            TargetMethod.Name: "Split",
                            Instance: IPropertyReferenceOperation { Property.Name: "Id" } instance
                        } split
                    }
                && Read(instance.Instance)?.Kind == Kind.Instance
                && split.Arguments.All(a =>
                    a.ArgumentKind == ArgumentKind.DefaultValue
                    || a.Value.ConstantValue is { HasValue: true, Value: "/" }
                )
            )
                return new(Kind.InstanceGuid);
            return null;
        }
    }
}
