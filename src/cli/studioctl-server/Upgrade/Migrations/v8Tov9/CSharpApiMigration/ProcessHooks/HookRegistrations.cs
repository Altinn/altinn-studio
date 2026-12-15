using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration.ProcessHooks;

/// <summary>
/// A registration of a v8 hook interface in the app's service collection, in any of the forms
/// <c>Add{Transient,Scoped,Singleton}</c> and <c>TryAdd*</c> take: type arguments, <c>typeof</c> operands, or a
/// factory, whose cast to the interface names it.
/// </summary>
/// <param name="Implementation">The registered class: the implementation type, or the type a factory returns.</param>
/// <param name="ServiceTypes">The nodes that name the v8 interface: a type argument, a <c>typeof</c> operand, casts in a factory.</param>
internal sealed record HookRegistration(
    ScannedCSharpFile File,
    InvocationExpressionSyntax Invocation,
    HookFamily Family,
    ITypeSymbol? Implementation,
    IReadOnlyList<TypeSyntax> ServiceTypes,
    bool RegistersByType
);

/// <summary>
/// Finds and retargets the app's registrations of v8 hooks. Only registrations of classes the port moved to v9
/// are changed: a registration of a package's class keeps the v8 interface, which that class still implements.
/// </summary>
internal static class HookRegistrations
{
    private static readonly HashSet<string> _registrationTypes =
    [
        "Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions",
    ];

    private static readonly HashSet<string> _registrationMethods =
    [
        "AddTransient",
        "AddScoped",
        "AddSingleton",
        "TryAddTransient",
        "TryAddScoped",
        "TryAddSingleton",
    ];

    /// <summary>The registrations of the families' v8 interfaces in files with a semantic model.</summary>
    public static IReadOnlyList<HookRegistration> Find(
        IReadOnlyList<ScannedCSharpFile> files,
        IReadOnlyList<HookFamily> families
    )
    {
        var registrations = new List<HookRegistration>();
        foreach (var file in files)
        {
            if (file.SemanticModel is not { } model)
            {
                continue;
            }

            foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Registration(file, model, invocation, families) is { } registration)
                {
                    registrations.Add(registration);
                }
            }
        }

        return registrations;
    }

    private static HookRegistration? Registration(
        ScannedCSharpFile file,
        SemanticModel model,
        InvocationExpressionSyntax invocation,
        IReadOnlyList<HookFamily> families
    )
    {
        if (
            CSharpSemanticQueries.InvokedName(invocation) is not { } invokedName
            || !_registrationMethods.Contains(invokedName.Identifier.ValueText)
            || model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
            || !_registrationTypes.Contains((method.ReducedFrom ?? method).ContainingType.ToDisplayString())
        )
        {
            return null;
        }

        var serviceTypes = new List<TypeSyntax>();
        ITypeSymbol? service;
        ITypeSymbol? implementation;
        if (method.IsGenericMethod)
        {
            service = method.TypeArguments[0];
            implementation = method.TypeArguments.Length > 1 ? method.TypeArguments[1] : null;
            if (invokedName is GenericNameSyntax generic)
            {
                serviceTypes.Add(generic.TypeArgumentList.Arguments[0]);
            }
        }
        else
        {
            // TryAdd* names the parameter "service".
            var serviceType =
                TypeOfArgument(invocation, method, "serviceType") ?? TypeOfArgument(invocation, method, "service");
            service = serviceType is null ? null : model.GetTypeInfo(serviceType).Type;
            if (serviceType is not null)
            {
                serviceTypes.Add(serviceType);
            }

            implementation = TypeOfArgument(invocation, method, "implementationType") is { } implementationType
                ? model.GetTypeInfo(implementationType).Type
                : null;
        }

        if (service is not INamedTypeSymbol serviceSymbol || Family(serviceSymbol, families) is not { } family)
        {
            return null;
        }

        var factory = Argument(invocation, method, "implementationFactory");
        if (factory is not null)
        {
            serviceTypes.AddRange(
                factory
                    .DescendantNodesAndSelf()
                    .OfType<CastExpressionSyntax>()
                    .Where(cast =>
                        model.GetTypeInfo(cast.Type).Type is INamedTypeSymbol type && Family(type, families) == family
                    )
                    .Select(static cast => cast.Type)
            );
            implementation = FactoryResult(factory, model);
        }
        else
        {
            implementation ??= service;
        }

        return new HookRegistration(
            file,
            invocation,
            family,
            implementation,
            serviceTypes,
            factory is null && !method.Name.StartsWith("TryAdd", StringComparison.Ordinal)
        );
    }

    private static HookFamily? Family(INamedTypeSymbol type, IReadOnlyList<HookFamily> families) =>
        CSharpSemanticQueries.IsAltinnAppSymbol(type)
            ? families.FirstOrDefault(family => family.V8Interface == type.ToDisplayString())
            : null;

    /// <summary>The class a factory lambda returns, looking through casts; <c>null</c> when it is not one expression.</summary>
    private static ITypeSymbol? FactoryResult(ExpressionSyntax factory, SemanticModel model)
    {
        if (factory is not LambdaExpressionSyntax { ExpressionBody: { } body })
        {
            return null;
        }

        while (body is CastExpressionSyntax or ParenthesizedExpressionSyntax)
        {
            body = body is CastExpressionSyntax cast
                ? cast.Expression
                : ((ParenthesizedExpressionSyntax)body).Expression;
        }

        return model.GetTypeInfo(body).Type;
    }

    private static TypeSyntax? TypeOfArgument(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        string parameter
    ) => Argument(invocation, method, parameter) is TypeOfExpressionSyntax typeOf ? typeOf.Type : null;

    /// <summary>The argument for <paramref name="parameter"/>, passed by name or by position.</summary>
    private static ExpressionSyntax? Argument(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        string parameter
    )
    {
        var arguments = invocation.ArgumentList.Arguments;
        if (
            arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter) is
            { } named
        )
        {
            return named.Expression;
        }

        var index = method.Parameters.Select(static p => p.Name).ToList().IndexOf(parameter);
        return index >= 0 && index < arguments.Count && arguments[index].NameColon is null
            ? arguments[index].Expression
            : null;
    }
}
