using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed record Form(V8DataType Data, IReadOnlyList<string> Tasks, bool Delete, bool Conflict);

internal sealed class Configuration
{
    public string AppId { get; } = "App";
    public Dictionary<string, Form> Forms { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string?> Tasks { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, V8FormField> Values { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, V8FormField> Texts { get; } = new(StringComparer.Ordinal);
    public bool InvalidValues { get; }
    public bool InvalidTexts { get; }
    private readonly Dictionary<string, string> _versions = new(StringComparer.OrdinalIgnoreCase);

    public string Package(string name) => _versions.TryGetValue(name, out var version) ? $"{name} {version}" : name;

    public Configuration(
        FormsApplicationMetadataDocument? metadata,
        FormsProcessDocument? process,
        IEnumerable<ProjectFileDocument> projects
    )
    {
        foreach (var project in projects)
        {
            foreach (var package in ProjectFile.Read(project).References.Packages)
                if (
                    package is
                    { Operation: ProjectReferenceItems.Operation.Include, VersionAttribute: true, Version: { } version }
                )
                    _versions.TryAdd(package.Name, version);
        }

        if (process != null)
        {
            var parser = new V8ProcessParser(process);
            foreach (var entry in process.Tasks)
                if (parser.TryParse(entry, out var task, out _))
                    Tasks.TryAdd(task.Id, task.TaskType?.Trim());
        }
        if (metadata == null)
            return;
        var v8 = new V8ApplicationMetadataParser(metadata);
        var v9 = new V9ApplicationMetadataParser(metadata);
        if (v9.TryParseApplication(out var app, out _))
            AppId = app.Id.ToString();
        InvalidValues = !v8.TryParseDataFields(out var data, out _);
        foreach (var field in data)
            InvalidValues |= !Values.TryAdd(field.Id, field);
        InvalidTexts = !v8.TryParsePresentationFields(out var texts, out _);
        foreach (var field in texts)
            InvalidTexts |= !Texts.TryAdd(field.Id, field);
        foreach (var entry in metadata.DataTypes)
        {
            if (!v8.TryParse(entry, out var before, out _) || !v9.TryParse(entry, out var after, out _))
                continue;
            bool conflict = !TaskBinding.TryCarry(before, after, out var tasks) || v8.FindDataType(before.Id) == null;
            _ = v9.TryParseDeletion(entry, out _, out var delete, out _);
            Forms[before.Id] = new(before, tasks ?? [], delete == true, conflict);
        }
    }
}

internal sealed record Body(CSharpFile File, IMethodSymbol Method, SyntaxNode Declaration, IOperation Code)
{
    public string Name => $"{Method.ContainingType.Name}.{Method.Name}";
    public IEnumerable<IOperation> Operations => Code.DescendantsAndSelf();
    public IEnumerable<Storage> Calls =>
        Operations.OfType<IInvocationOperation>().Select(Storage.Read).OfType<Storage>();
}

internal sealed record Entry(Body Body, Hook? Hook, bool Creation, bool Callback)
{
    public bool Service => !Creation && Hook == null;
    public IParameterSymbol Input => Body.Method.Parameters[Hook?.Contract.Instance ?? 0];
    public TaskScope? Filter { get; } =
        Hook is { Contract.Task: true, Declaration: { } method }
            ? TaskScope.Analyze(method, Hook.Model, Hook.Method.Parameters[0])
            : null;
}

internal sealed record Edge(Body From, IOperation Call, IMethodSymbol To);

internal sealed record Route(Entry Start, int Depth, bool Delegate, Edge? Via);

/// <summary>Index dispatch once, including calls outside the workflow. A helper can take a mutator only
/// if every caller can supply it, including callers through an app interface.</summary>
internal sealed class Transition
{
    public const int Limit = 12;
    public Dictionary<IMethodSymbol, Body> Bodies { get; } = new(SymbolEqualityComparer.Default);
    public Dictionary<IMethodSymbol, List<Route>> Routes { get; } = new(SymbolEqualityComparer.Default);
    public Dictionary<IMethodSymbol, List<IMethodSymbol>> Dispatch { get; } = new(SymbolEqualityComparer.Default);
    public HashSet<IMethodSymbol> Exclusive { get; } = new(SymbolEqualityComparer.Default);
    public List<Entry> Entries { get; } = [];
    public HashSet<IMethodSymbol> BaseConstructors { get; } = new(SymbolEqualityComparer.Default);
    public List<Edge> Distant { get; } = [];
    private readonly ILookup<IMethodSymbol, Edge> _to;
    private readonly ILookup<IMethodSymbol, Edge> _from;

    public IEnumerable<Edge> Callers(IMethodSymbol method) => _to[method.OriginalDefinition];

    public IEnumerable<Edge> Calls(IMethodSymbol method) => _from[method.OriginalDefinition];

    public Transition(IReadOnlyList<CSharpFile> files, List<Hook> hooks, Configuration config, CancellationToken token)
    {
        var scanned = new FileScan?[files.Count];
        Parallel.For(
            0,
            files.Count,
            new ParallelOptions { CancellationToken = token },
            index => scanned[index] = ScanFile(files[index], token)
        );
        foreach (var item in scanned)
        {
            if (item is null)
                continue;
            foreach (var ctor in item.BaseConstructors)
                BaseConstructors.Add(ctor);
            foreach (var type in item.Types)
                Index(type);
        }

        if (!HasAnyEntry(hooks))
        {
            _to = Array.Empty<Edge>().ToLookup<Edge, IMethodSymbol>(e => e.To, SymbolEqualityComparer.Default);
            _from = Array
                .Empty<Edge>()
                .ToLookup<Edge, IMethodSymbol>(e => e.From.Method, SymbolEqualityComparer.Default);
            return;
        }

        var fileBodies = new List<Body>?[files.Count];
        var fileEdges = new List<Edge>?[files.Count];
        Parallel.For(
            0,
            files.Count,
            new ParallelOptions { CancellationToken = token },
            index =>
            {
                if (scanned[index] is not { Methods.Count: > 0 } item || files[index].Semantics is not { } model)
                    return;
                var bodies = new List<Body>(item.Methods.Count);
                var edges = new List<Edge>();
                var seenMethods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                foreach (var node in item.Methods)
                {
                    token.ThrowIfCancellationRequested();
                    var method = model.GetDeclaredSymbol(node, token) switch
                    {
                        IMethodSymbol m => m.OriginalDefinition,
                        IPropertySymbol p => p.GetMethod?.OriginalDefinition,
                        _ => null,
                    };
                    if (
                        method is null
                        || !seenMethods.Add(method)
                        || model.GetOperation((node as PropertyDeclarationSyntax)?.ExpressionBody ?? node, token)
                            is not { } operation
                    )
                        continue;
                    var body = new Body(files[index], method, node, operation);
                    bodies.Add(body);
                    edges.AddRange(Edges(body));
                }
                fileBodies[index] = bodies;
                fileEdges[index] = edges;
            }
        );

        var allEdges = new List<Edge>();
        for (var i = 0; i < files.Count; i++)
        {
            if (fileBodies[i] is not { } bodies)
                continue;
            var added = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            foreach (var body in bodies)
            {
                if (Bodies.TryAdd(body.Method, body))
                    added.Add(body.Method);
            }
            if (fileEdges[i] is { } edges)
            {
                foreach (var edge in edges)
                {
                    if (added.Contains(edge.From.Method))
                        allEdges.Add(edge);
                }
            }
        }
        _to = allEdges.ToLookup<Edge, IMethodSymbol>(e => e.To, SymbolEqualityComparer.Default);
        _from = allEdges.ToLookup<Edge, IMethodSymbol>(e => e.From.Method, SymbolEqualityComparer.Default);
        foreach (var hook in hooks)
            if (Bodies.TryGetValue(hook.Method, out var body))
                Entries.Add(new(body, hook, false, true));
        foreach (var (contract, implementations) in Dispatch)
        {
            if (!AppLibrary.Declares(contract))
                continue;
            bool creation =
                contract is { Name: "DataCreation", Parameters: [{ Type.Name: "Instance" }, _, _] }
                && contract.ContainingType.ToDisplayString() == "Altinn.App.Core.Features.IInstantiationProcessor";
            if (
                !creation
                && !(
                    contract is { Name: "Execute", Parameters: [{ Type.Name: "ServiceTaskContext" }] }
                    && contract.ContainingType.ToDisplayString()
                        == "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.IServiceTask"
                )
            )
                continue;
            foreach (var method in implementations)
            {
                if (
                    !Bodies.TryGetValue(method, out var body)
                    || body.Declaration is not MethodDeclarationSyntax declaration
                )
                    continue;
                if (
                    creation
                    && (
                        method.IsVirtual
                        || method.IsAbstract
                        || method.IsOverride
                        || declaration.ExplicitInterfaceSpecifier != null
                        || declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
                    )
                )
                    continue;
                Entries.Add(new(body, null, creation, !creation || config.Forms.Values.Any(f => f.Data.AutoCreate)));
            }
        }
        foreach (var entry in Entries.OrderBy(e => e.Creation))
            Trace(entry);
        var roots = Entries
            .Where(e => !e.Creation)
            .Select(e => e.Body.Method)
            .ToHashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        Exclusive.UnionWith(Routes.Where(pair => pair.Value.Any(r => !r.Start.Creation)).Select(pair => pair.Key));
        while (
            Exclusive.RemoveWhere(m =>
                !roots.Contains(m)
                && Callers(m).Any(e => e.Call is IMethodReferenceOperation || !Exclusive.Contains(e.From.Method))
            ) > 0
        )
        {
            token.ThrowIfCancellationRequested();
        }
    }

    private sealed record FileScan(
        List<IMethodSymbol> BaseConstructors,
        List<INamedTypeSymbol> Types,
        List<SyntaxNode> Methods
    );

    private static FileScan? ScanFile(CSharpFile file, CancellationToken token)
    {
        if (file.Semantics is not { } model)
            return null;
        var baseConstructors = new List<IMethodSymbol>();
        var types = new List<INamedTypeSymbol>();
        var methods = new List<SyntaxNode>();
        foreach (var node in file.Root.DescendantNodes())
        {
            switch (node)
            {
                case PrimaryConstructorBaseTypeSyntax baseCall
                    when model.GetSymbolInfo(baseCall, token).Symbol is IMethodSymbol parent:
                    baseConstructors.Add(parent.OriginalDefinition);
                    break;
                case TypeDeclarationSyntax type when ApiUses.MayHaveBaseTypes(type) || HasOverrideMember(type):
                    if (model.GetDeclaredSymbol(type, token) is { } symbol)
                        types.Add(symbol);
                    break;
                case BaseMethodDeclarationSyntax method
                    when method.Body is not null || method.ExpressionBody is not null:
                case AccessorDeclarationSyntax accessor
                    when accessor.Body is not null || accessor.ExpressionBody is not null:
                case PropertyDeclarationSyntax { ExpressionBody: not null }:
                    methods.Add(node);
                    break;
            }
        }
        return new FileScan(baseConstructors, types, methods);
    }

    private static bool HasOverrideMember(TypeDeclarationSyntax type)
    {
        foreach (var member in type.Members)
        {
            if (member.Modifiers.Any(SyntaxKind.OverrideKeyword))
                return true;
        }
        return false;
    }

    private bool HasAnyEntry(List<Hook> hooks)
    {
        if (hooks.Count > 0)
            return true;
        foreach (var contract in Dispatch.Keys)
        {
            if (!AppLibrary.Declares(contract))
                continue;
            const string features = "Altinn.App.Core.Features.";
            var type = contract.ContainingType.ToDisplayString();
            if (
                (
                    contract is { Name: "DataCreation", Parameters: [{ Type.Name: "Instance" }, _, _] }
                    && type == features + "IInstantiationProcessor"
                )
                || (
                    contract is { Name: "Execute", Parameters: [{ Type.Name: "ServiceTaskContext" }] }
                    && type == "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.IServiceTask"
                )
                || type
                    is features + "Validation.IInstanceValidator"
                        or features + "IInstanceValidator"
                        or features + "ITaskValidator"
                        or features + "IDataElementValidator"
                        or features + "IFormDataValidator"
                        or features + "IValidator"
                        or features + "IProcessExclusiveGateway"
                        or "Altinn.App.Core.EFormidling.Interface.IEFormidlingMetadata"
                        or "Altinn.App.Core.EFormidling.Interface.IEFormidlingReceivers"
                || (type == "Altinn.App.Core.Internal.Pdf.IPdfService" && contract.Name == "GenerateAndStorePdf")
                || (type == features + "IDataProcessor" && contract.Name == "ProcessDataRead")
            )
                return true;
        }
        return false;
    }

    private void Index(INamedTypeSymbol type)
    {
        void Map(IMethodSymbol key, IMethodSymbol implementation)
        {
            if (!Dispatch.TryGetValue(key.OriginalDefinition, out var list))
                Dispatch[key.OriginalDefinition] = list = [];
            if (!list.Contains(implementation.OriginalDefinition, SymbolEqualityComparer.Default))
                list.Add(implementation.OriginalDefinition);
        }
        foreach (var contract in type.AllInterfaces)
        {
            foreach (var member in contract.GetMembers().OfType<IMethodSymbol>())
                if (
                    type.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation
                    && !implementation.DeclaringSyntaxReferences.IsEmpty
                )
                    Map(member, implementation);
        }
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
            for (var parent = method.OverriddenMethod; parent != null; parent = parent.OverriddenMethod)
                Map(parent, method);
    }

    private IEnumerable<Edge> Edges(Body body)
    {
        foreach (var operation in body.Operations)
        {
            var target = operation switch
            {
                IInvocationOperation i => i.TargetMethod.ReducedFrom ?? i.TargetMethod,
                IObjectCreationOperation o => o.Constructor,
                IMethodReferenceOperation r => r.Method,
                IPropertyReferenceOperation p => p.Property.GetMethod ?? p.Property.SetMethod,
                _ => null,
            };
            if (target?.OriginalDefinition is not { } method)
                continue;
            if (!method.DeclaringSyntaxReferences.IsEmpty)
                yield return new(body, operation, method);
            if (Dispatch.TryGetValue(method, out var implementations))
                foreach (var implementation in implementations)
                    if (!Same(method, implementation))
                        yield return new(body, operation, implementation);
        }
    }

    private void Trace(Entry start)
    {
        var queue = new Queue<(IMethodSymbol Method, Route Route)>();
        queue.Enqueue((start.Body.Method, new(start, 0, false, null)));
        var seen = new Dictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);
        while (queue.TryDequeue(out var item))
        {
            var (method, route) = item;
            if (seen.TryGetValue(method, out var indirect) && (!indirect || route.Delegate))
                continue;
            seen[method] = route.Delegate;
            if (!Routes.TryGetValue(method, out var paths))
                Routes[method] = paths = [];
            paths.RemoveAll(p => p.Start == start);
            paths.Add(route);
            foreach (var edge in Calls(method))
            {
                if (route.Depth == Limit)
                {
                    if (!seen.ContainsKey(edge.To) && !start.Creation)
                        Distant.Add(edge);
                    continue;
                }
                queue.Enqueue(
                    (
                        edge.To,
                        new(start, route.Depth + 1, route.Delegate || edge.Call is IMethodReferenceOperation, edge)
                    )
                );
            }
        }
    }
}
