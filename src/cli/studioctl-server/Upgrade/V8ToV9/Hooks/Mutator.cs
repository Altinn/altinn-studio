using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed class Mutator(Transition graph, Identity identity, Changes changes, IReadOnlyList<CSharpFile> files)
{
    public const string FullName = "Altinn.App.Core.Features.IInstanceDataMutator";
    private readonly Dictionary<IMethodSymbol, MethodPlan> _plans = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<IMethodSymbol, int?> _instances = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<IMethodSymbol, string> _blocked = new(SymbolEqualityComparer.Default);
    public IReadOnlyDictionary<IMethodSymbol, MethodPlan> Plans => _plans;

    public void Prepare()
    {
        foreach (var (method, routes) in graph.Routes)
        {
            if (!graph.Bodies.TryGetValue(method, out var body) || routes.All(r => r.Start.Creation))
                continue;
            var plan = new MethodPlan(body, routes.Where(r => !r.Start.Creation).ToList(), changes);
            _plans.Add(method, plan);
            if (!plan.Root && Unsupported(plan) is { } why)
                _blocked.Add(method, why);
        }
        // A signature changes together with all implementations and with every caller up to an entry.
        bool changed;
        do
        {
            changed = false;
            foreach (var plan in _plans.Values.Where(p => !p.Root && !_blocked.ContainsKey(p.Method)))
            {
                var method = plan.Method;
                foreach (var (contract, implementations) in Contracts(method))
                {
                    var other = implementations.FirstOrDefault(m => !_plans.ContainsKey(m) || _blocked.ContainsKey(m));
                    if (other == null)
                        continue;
                    var why =
                        _blocked.GetValueOrDefault(other)
                        ?? "it is called from code that does not run in the process transition";
                    _blocked[method] =
                        $"it implements {contract.ContainingType.Name}.{contract.Name} with {other.ContainingType.Name}.{other.Name}, which cannot get the mutator: {why}";
                    changed = true;
                    break;
                }
                if (graph.Callers(method).FirstOrDefault(e => _blocked.ContainsKey(e.From.Method)) is { } caller)
                {
                    _blocked[method] =
                        $"it is called from {caller.From.Name}, which cannot get the mutator: {_blocked[caller.From.Method]}";
                    changed = true;
                }
            }
        } while (changed);
    }

    private IEnumerable<KeyValuePair<IMethodSymbol, List<IMethodSymbol>>> Contracts(IMethodSymbol method) =>
        graph.Dispatch.Where(pair =>
            pair.Key.ContainingType.TypeKind == TypeKind.Interface
            && pair.Value.Contains(method, SymbolEqualityComparer.Default)
        );

    private string? Unsupported(MethodPlan plan)
    {
        var method = plan.Method;
        if (!graph.Exclusive.Contains(method))
            return "it is called from code that does not run in the process transition";
        if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation))
            return "it is not a method that can take another parameter";
        if (method.IsExtensionMethod)
            return "it is an extension method";
        if (
            method.IsVirtual
            || method.IsAbstract
            || method.IsOverride
            || Contracts(method).Any(p => p.Key.DeclaringSyntaxReferences.IsEmpty)
        )
            return "it implements or overrides a member outside the app's own interfaces, which must change with it";
        if (
            plan.Body.Declaration is not MethodDeclarationSyntax declaration
            || declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
        )
            return "it is not a method of the app that the upgrade can change";
        foreach (var ctor in method.ContainingType.InstanceConstructors)
            if (
                ctor.Parameters.Any(p => p.Type.Name == "Instance" || Storage.ClientOf(p.Type) != null)
                && graph.Callers(ctor).FirstOrDefault(e => e.Call is IObjectCreationOperation) is { } site
            )
                return $"it gets the instance or a Storage client through its constructor ({site.Call.Syntax})";
        return null;
    }

    public bool CheckThreading(MethodPlan plan)
    {
        if (!_blocked.TryGetValue(plan.Method, out var reason))
            return true;
        var callers = graph.Callers(plan.Method).ToArray();
        var others = callers
            .Where(e =>
                !plan.Routes.Any(r => r.Start.Body == e.From)
                && (graph.Exclusive.Contains(plan.Method) || !graph.Exclusive.Contains(e.From.Method))
            )
            .Select(e => e.From.Name)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        var origin =
            others.Count == 0
                ? $"from {plan.Entry.Body.Name}"
                : $"both from {plan.Entry.Body.Name} and from {string.Join(", ", others)}";
        string why = $"is called {origin}; it was left unchanged ({reason})";
        if (!graph.Exclusive.Contains(plan.Method))
            why = callers.Any(e => e.Call is IMethodReferenceOperation)
                ? "is used as a delegate, which the upgrade does not follow; it was left unchanged"
                : $"is called {origin}, which do not run only in the process transition; it was left unchanged";
        foreach (var call in plan.Calls)
        {
            if (call.Writes)
                plan.Manual(
                    call.Node,
                    $"{plan.Name} writes to Storage with {call.Member} and {why}. Give the process-hook path its own method that takes IInstanceDataMutator."
                );
            else if (plan.Moved.Contains(call))
                plan.Warn(
                    call.Node,
                    $"{call.Member} still reads Storage directly in {plan.Name}, which cannot get the mutator ({reason}). The read works while the process is transitioning, but it does not see what the step changed before it."
                );
        }
        plan.DiscardEdits();
        return false;
    }

    public void Apply()
    {
        var queue = new Queue<MethodPlan>(_plans.Values.Where(p => p.NeedsMutator));
        var edited = new HashSet<SyntaxNode>();
        while (queue.TryDequeue(out var plan))
        {
            if (plan.Root || _instances.ContainsKey(plan.Method))
                continue;
            var contracts = Contracts(plan.Method).ToList();
            var family = contracts
                .SelectMany(c => c.Value)
                .Prepend(plan.Method)
                .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default)
                .Select(m => _plans[m])
                .ToList();
            var sites = family.SelectMany(p => graph.Callers(p.Method)).DistinctBy(e => e.Call.Syntax).ToList();
            int? instance = plan
                .Method.Parameters.FirstOrDefault(p =>
                    p.Type.ToDisplayString() == "Altinn.Platform.Storage.Interface.Models.Instance"
                    && sites.All(e => identity.Of(Identity.Argument(e.Call, p.Ordinal)) == Part.Instance)
                )
                ?.Ordinal;
            var remove = plan
                .Method.Parameters.Where(p =>
                    Storage.ClientOf(p.Type) != null
                    && family.All(m => !m.Uses(m.Method.Parameters[p.Ordinal]))
                    && sites.All(e => Identity.Argument(e.Call, p.Ordinal) != null)
                )
                .Select(p => p.Ordinal)
                .ToHashSet();
            foreach (var member in family)
            {
                member.NeedsMutator = true;
                _instances[member.Method] = instance;
                if (member.Body.Declaration is MethodDeclarationSyntax declaration)
                {
                    var type = member.Written(
                        TypeNames.Written(FullName, declaration.ParameterList, member.File.Semantics, changes.Names)
                    );
                    member.Replace(
                        declaration.ParameterList,
                        _ => Parameters(declaration.ParameterList, type, member.Mutator, instance, remove)
                    );
                }
            }
            foreach (var contract in contracts)
            {
                foreach (var reference in contract.Key.DeclaringSyntaxReferences)
                    if (
                        reference.GetSyntax() is MethodDeclarationSyntax method
                        && files.FirstOrDefault(f => f.Root.SyntaxTree == reference.SyntaxTree) is { } file
                    )
                    {
                        var type = TypeNames.Written(FullName, method.ParameterList, file.Semantics, changes.Names);
                        changes.Import(file, type.Import);
                        changes.Replace(
                            file,
                            method.ParameterList,
                            Parameters(method.ParameterList, type.Name, "dataMutator", instance, remove)
                        );
                    }
            }
            foreach (var site in sites)
            {
                if (
                    site.Call is not IInvocationOperation { Syntax: InvocationExpressionSyntax call } operation
                    || !edited.Add(call)
                    || !_plans.TryGetValue(site.From.Method, out var caller)
                )
                    continue;
                caller.NeedsMutator = true;
                queue.Enqueue(caller);
                string parameter =
                    _plans.GetValueOrDefault(operation.TargetMethod.OriginalDefinition)?.Mutator ?? "dataMutator";
                var ordinals = call
                    .ArgumentList.Arguments.Select(a =>
                        operation.Arguments.FirstOrDefault(arg => arg.Syntax == a)?.Parameter?.Ordinal ?? -1
                    )
                    .ToArray();
                caller.Replace(
                    call.ArgumentList,
                    current =>
                    {
                        var list = (ArgumentListSyntax)current;
                        ArgumentSyntax? Edit(ArgumentSyntax arg, int i)
                        {
                            if (remove.Contains(ordinals[i]))
                                return null;
                            if (instance != ordinals[i])
                                return arg;
                            return arg.WithExpression(ParseExpression(caller.Mutator).WithTriviaFrom(arg.Expression))
                                .WithNameColon(arg.NameColon?.WithName(IdentifierName(parameter)));
                        }
                        var first = instance == null ? Argument(ParseExpression(caller.Mutator)) : null;
                        return list.WithArguments(Separated(list.Arguments, Edit, first));
                    }
                );
            }
        }
        foreach (var plan in _plans.Values)
        {
            plan.Report();
            if (
                !plan.Changed
                || plan.Entry.Hook?.Method is { } hook && Same(plan.Method, hook)
                || plan.Body.Declaration is not MethodDeclarationSyntax declaration
            )
                continue;
            var method = plan.Apply(declaration);
            if (_instances.GetValueOrDefault(plan.Method) is { } index)
            {
                var p = declaration.ParameterList.Parameters[index];
                if (
                    method
                        .DescendantNodes()
                        .OfType<IdentifierNameSyntax>()
                        .Any(n => n.Identifier.ValueText == p.Identifier.ValueText)
                )
                {
                    var local = ParseStatement($"{p.Type} {p.Identifier.Text} = {plan.Mutator}.Instance;");
                    method =
                        method.ExpressionBody?.Expression is AwaitExpressionSyntax awaited
                        && plan.Async
                        && plan.Method.ReturnType.ToDisplayString() == "System.Threading.Tasks.Task"
                            ? MethodBody.Block(method, [local, ExpressionStatement(awaited)], plan.Ending)
                            : MethodBody.Prepend(method, [local], plan.Ending);
                }
            }
            changes.Replace(plan.File, declaration, method);
            foreach (var @namespace in plan.Imports)
                changes.Import(plan.File, @namespace);
        }
        RemoveClients();
    }

    private static ParameterListSyntax Parameters(
        ParameterListSyntax list,
        TypeSyntax type,
        string name,
        int? index,
        HashSet<int> remove
    )
    {
        var parameter = Parameter(Identifier(name)).WithType(type.WithTrailingTrivia(Space));
        ParameterSyntax? Edit(ParameterSyntax current, int i)
        {
            if (remove.Contains(i))
                return null;
            return index == i ? parameter.WithTriviaFrom(current) : current;
        }
        return list.WithParameters(Separated(list.Parameters, Edit, index == null ? parameter : null));
    }

    // The line break belongs to the preceding comma, but the indentation belongs to the item.
    private static SeparatedSyntaxList<T> Separated<T>(
        SeparatedSyntaxList<T> original,
        Func<T, int, T?> edit,
        T? first = null
    )
        where T : SyntaxNode
    {
        var items = new List<SyntaxNodeOrToken>();
        var comma = Token(SyntaxKind.CommaToken).WithTrailingTrivia(Space);
        if (first != null)
        {
            if (original.Count > 0)
            {
                var open = original[0].GetFirstToken().GetPreviousToken();
                if (open.TrailingTrivia is [.., { RawKind: (int)SyntaxKind.EndOfLineTrivia } line])
                {
                    first = first.WithLeadingTrivia(original[0].GetLeadingTrivia().TakeWhile(UsingDirectives.IsBlank));
                    comma = comma.WithTrailingTrivia(line);
                }
            }
            items.Add(first);
        }
        for (int i = 0; i < original.Count; i++)
        {
            if (edit(original[i], i) is not { } item)
                continue;
            if (items.Count > 0)
                items.Add(i == 0 ? comma : original.GetSeparator(i - 1));
            else if (i > 0 && item.GetLeadingTrivia().All(UsingDirectives.IsBlank))
                item = item.WithLeadingTrivia(original[0].GetLeadingTrivia().TakeWhile(UsingDirectives.IsBlank));
            items.Add(item);
        }
        return SeparatedList<T>(items);
    }

    private void RemoveClients()
    {
        foreach (
            var type in _plans
                .Values.Where(p => p.Changed)
                .Select(p => p.Method.ContainingType)
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
        )
        {
            if (type.InstanceConstructors.Any(c => graph.Callers(c).Any()))
                continue;
            foreach (var reference in type.DeclaringSyntaxReferences)
            {
                if (
                    reference.GetSyntax() is not TypeDeclarationSyntax owner
                    || files.FirstOrDefault(f => f.Root.SyntaxTree == reference.SyntaxTree) is not { } file
                    || file.Semantics is not { } model
                )
                    continue;
                var remove = new HashSet<ParameterSyntax>();
                foreach (var parameter in owner.ParameterList?.Parameters ?? [])
                {
                    if (
                        model.GetDeclaredSymbol(parameter) is not IParameterSymbol symbol
                        || Storage.ClientOf(symbol.Type) is not { } client
                    )
                        continue;
                    if (Used(symbol, null))
                        continue;
                    remove.Add(parameter);
                    changes.Report(
                        file,
                        parameter,
                        FindingKind.Warning,
                        $"removed the {client} that {type.Name} no longer uses."
                    );
                }
                foreach (var field in owner.Members.OfType<FieldDeclarationSyntax>())
                {
                    if (
                        field.Declaration.Variables is not [{ Initializer: null } variable]
                        || model.GetDeclaredSymbol(variable)
                            is not IFieldSymbol { DeclaredAccessibility: Accessibility.Private, IsStatic: false } symbol
                        || Storage.ClientOf(symbol.Type) is not { } client
                    )
                        continue;
                    var assignments = owner
                        .Members.OfType<ConstructorDeclarationSyntax>()
                        .SelectMany(c => c.Body?.DescendantNodes(n => n is BlockSyntax) ?? [])
                        .OfType<ExpressionStatementSyntax>()
                        .Where(s =>
                            model.GetOperation(s.Expression) is ISimpleAssignmentOperation a
                            && Same(Identity.Symbol(a.Target), symbol)
                            && Identity.Symbol(a.Value) is IParameterSymbol
                        )
                        .ToList();
                    if (
                        assignments is not [var assignment]
                        || Used(symbol, assignment)
                        || model.GetOperation(assignment.Expression) is not ISimpleAssignmentOperation value
                        || Identity.Symbol(value.Value) is not IParameterSymbol param
                        || param.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not ParameterSyntax syntax
                    )
                        continue;
                    changes.Remove(file, field);
                    changes.Remove(file, assignment);
                    if (!Used(param, assignment))
                        remove.Add(syntax);
                    changes.Report(
                        file,
                        field,
                        FindingKind.Warning,
                        $"removed the {client} that {type.Name} no longer uses."
                    );
                }
                foreach (var group in remove.GroupBy(p => p.Parent).Where(g => g.Key is ParameterListSyntax))
                {
                    if (group.Key is not ParameterListSyntax list)
                        continue;
                    if (list.Parent == owner && list.Parameters.All(remove.Contains))
                        changes.Replace(
                            file,
                            owner,
                            n =>
                            {
                                var t = ((TypeDeclarationSyntax)n).WithParameterList(null);
                                return t.TypeParameterList is { } generic
                                    ? t.WithTypeParameterList(generic.WithTrailingTrivia(list.GetTrailingTrivia()))
                                    : t.WithIdentifier(t.Identifier.WithTrailingTrivia(list.GetTrailingTrivia()));
                            }
                        );
                    else
                        changes.Replace(
                            file,
                            list,
                            node =>
                            {
                                var current = (ParameterListSyntax)node;
                                return current.WithParameters(
                                    Separated(
                                        current.Parameters,
                                        (p, i) => remove.Contains(list.Parameters[i]) ? null : p
                                    )
                                );
                            }
                        );
                }
            }
            bool Used(ISymbol symbol, SyntaxNode? ignore)
            {
                foreach (var part in type.DeclaringSyntaxReferences)
                {
                    var source = files.FirstOrDefault(f => f.Root.SyntaxTree == part.SyntaxTree);
                    if (source?.Semantics is not { } semantics)
                        return true;
                    foreach (var name in part.GetSyntax().DescendantNodes().OfType<IdentifierNameSyntax>())
                    {
                        if (
                            name.Identifier.ValueText != symbol.Name
                            || !Same(semantics.GetSymbolInfo(name).Symbol, symbol)
                            || ignore?.Span.Contains(name.Span) == true && ignore.SyntaxTree == name.SyntaxTree
                        )
                            continue;
                        if (!_plans.Values.Any(p => p.File == source && p.Removed(name)))
                            return true;
                    }
                }
                return false;
            }
        }
    }
}
