using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal sealed record Contract(string Old, string Member, string Event)
{
    public const string Namespace = "Altinn.App.Core.Features.Process";
    public string Handler => $"IOn{Event}Handler";
    public bool Task => Old != "IProcessEnd";
    public int Instance => Task ? 1 : 0;

    private static readonly Contract[] _all =
    [
        new("IProcessTaskStart", "Start", "TaskStarting"),
        new("IProcessTaskEnd", "End", "TaskEnding"),
        new("IProcessTaskAbandon", "Abandon", "TaskAbandoning"),
        new("IProcessEnd", "End", "ProcessEnded"),
    ];

    public static Contract? Of(ITypeSymbol? service) =>
        AppLibrary.Declares(service)
            ? _all.FirstOrDefault(c => service?.ToDisplayString() == "Altinn.App.Core.Features." + c.Old)
            : null;
}

internal sealed record Registration(
    CSharpFile File,
    InvocationExpressionSyntax Invocation,
    Contract Contract,
    ITypeSymbol? Implementation,
    IMethodSymbol? Method,
    IReadOnlyList<TypeSyntax> References,
    bool ByType
)
{
    public static Registration? From(CSharpFile file, InvocationExpressionSyntax call)
    {
        var model = file.Semantics ?? throw new InvalidOperationException();
        if (
            model.GetOperation(call) is not IInvocationOperation operation
            || RemovableHook.ReadRegistration(operation) is not (INamedTypeSymbol service, var type, var factory)
            || Contract.Of(service) is not { } contract
        )
            return null;
        var references = new List<TypeSyntax>();
        if ((AppLibrary.Call(call)?.Method ?? call.Expression as SimpleNameSyntax) is GenericNameSyntax generic)
            references.Add(generic.TypeArgumentList.Arguments[0]);
        foreach (var argument in operation.Arguments)
            if (
                argument.Parameter?.Name is "service" or "serviceType"
                && argument.Value.Syntax is TypeOfExpressionSyntax operand
            )
                references.Add(operand.Type);
        if (factory != null)
            foreach (var cast in factory.Syntax.DescendantNodes().OfType<CastExpressionSyntax>())
                if (Same(model.GetTypeInfo(cast.Type).Type, service))
                    references.Add(cast.Type);
        return new(
            file,
            call,
            contract,
            type,
            type is INamedTypeSymbol named
                ? RemovableHook.Implementation(named, service, contract.Member)?.OriginalDefinition
                : null,
            references,
            factory is null && !operation.TargetMethod.Name.StartsWith("TryAdd", StringComparison.Ordinal)
        );
    }
}

internal sealed record Hook(
    CSharpFile Source,
    Contract Contract,
    INamedTypeSymbol Type,
    TypeDeclarationSyntax Owner,
    IMethodSymbol Method,
    MethodDeclarationSyntax? Declaration,
    BaseTypeSyntax? Base
)
{
    public SemanticModel Model => Source.Semantics ?? throw new InvalidOperationException();

    public static IEnumerable<Hook> Find(IReadOnlyList<CSharpFile> files)
    {
        var sources = files.ToDictionary(f => f.Root.SyntaxTree);
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var file in files)
        {
            foreach (var owner in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (!ApiUses.MayHaveBaseTypes(owner) || file.Semantics?.GetDeclaredSymbol(owner) is not { } type)
                    continue;
                foreach (var service in type.AllInterfaces)
                {
                    if (
                        Contract.Of(service) is not { } contract
                        || Implementation(type, service, contract.Member)?.OriginalDefinition is not { } method
                        || method.ContainingType.TypeKind == TypeKind.Interface
                        || AppLibrary.Declares(method)
                    )
                        continue;
                    if (
                        method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                            is MethodDeclarationSyntax { Parent: TypeDeclarationSyntax parent } declaration
                        && sources.TryGetValue(declaration.SyntaxTree, out var source)
                    )
                    {
                        if (!seen.Add(method))
                            continue;
                        var entry = parent.BaseList?.Types.FirstOrDefault(b =>
                            Same(source.Semantics?.GetTypeInfo(b.Type).Type, service)
                        );
                        yield return new(source, contract, method.ContainingType, parent, method, declaration, entry);
                    }
                    else if (seen.Add(type))
                        yield return new(file, contract, type, owner, method, null, null);
                }
            }
        }
    }

    public IEnumerable<TypeSyntax> Categories()
    {
        foreach (var name in Owner.DescendantNodes().OfType<GenericNameSyntax>())
        {
            if (
                name.Identifier.ValueText != "ILogger"
                || name.TypeArgumentList.Arguments is not [var category]
                || name.FirstAncestorOrSelf<MemberDeclarationSyntax>()
                    is not (FieldDeclarationSyntax or ConstructorDeclarationSyntax or TypeDeclarationSyntax)
            )
                continue;
            if (
                Model.GetTypeInfo(name).Type is INamedTypeSymbol logger
                && logger
                    .OriginalDefinition.ToDisplayString()
                    .StartsWith("Microsoft.Extensions.Logging.ILogger<", StringComparison.Ordinal)
                && Contract.Of(Model.GetTypeInfo(category).Type) == Contract
            )
                yield return category;
        }
    }

    public string? Obstacle(Dictionary<IMethodSymbol, string> calls)
    {
        if (Declaration is not { } method)
            return "it is declared in a package";
        if (method.Modifiers.Any(SyntaxKind.PartialKeyword))
            return "the method is partial";
        if (Method.IsAbstract || Method.IsVirtual || Method.IsOverride || method.Modifiers.Any(SyntaxKind.NewKeyword))
            return "it overrides or is overridden";
        for (var type = Type; type != null; type = type.BaseType)
            foreach (var member in type.GetMembers())
                if (
                    (member.Name == "Execute" || Contract.Task && member.Name == "ShouldRunForTask")
                    && member is not IMethodSymbol { Parameters.Length: not 1 }
                )
                    return $"it already has a member named {member.Name}";
        if (Method.Parameters.Length > Contract.Instance + 1 && Uses(method, Method.Parameters[^1], Model, null))
            return Contract.Task
                ? "it reads prefill, which v9 does not pass to task start; use IInstantiationProcessor.DataCreation, which gets it"
                : "it reads events, which v9 does not pass; read context.InstanceDataMutator.Instance.Process";
        if (method.ReturnType.GetLastToken().ValueText != "Task")
            return "its return type is not written as Task";
        if (calls.TryGetValue(Method, out var site))
            return $"the app calls it at {site}";
        if (Base != null)
            return null;
        return Owner.Modifiers.Any(SyntaxKind.PartialKeyword)
            ? "the hook interface is not on the same partial declaration as the method"
            : $"it gets {Contract.Old} from another type, which must change with it";
    }

    public static bool Uses(
        MethodDeclarationSyntax method,
        IParameterSymbol parameter,
        SemanticModel model,
        SyntaxNode? skip
    ) =>
        ((SyntaxNode?)method.Body ?? method.ExpressionBody)
            ?.DescendantNodes(n => n != skip)
            .OfType<IdentifierNameSyntax>()
            .Any(n => n.Identifier.ValueText == parameter.Name && Same(model.GetSymbolInfo(n).Symbol, parameter))
        == true;
}
