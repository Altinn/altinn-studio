using Microsoft.CodeAnalysis.Operations;

namespace Altinn.App.Analyzers;

/// <summary>
/// Reports code in a data processor's <c>ProcessDataRead</c> or an options provider that fails when the caller is not
/// a user: a call to <c>UserHelper.GetUserContext</c>, which throws without a user id, or a cast to
/// <c>Authenticated.User</c>. Both run for everyone who reads the form, and the app creates PDFs as the service owner,
/// so such code makes the PDF step fail. Only code written in the method itself is checked, not the methods it calls.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ReadHookUserAnalyzer : DiagnosticAnalyzer
{
    private static readonly SymbolEqualityComparer _comparer = SymbolEqualityComparer.Default;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [Diagnostics.Authorization.ReadHookRequiresUser];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startContext =>
        {
            if (!startContext.Options.AnalyzerConfigOptionsProvider.IsAltinnApp())
                return;

            var compilation = startContext.Compilation;
            var userHelper = compilation.GetTypeByMetadataName("Altinn.App.Core.Helpers.UserHelper");
            var user = compilation.GetTypeByMetadataName("Altinn.App.Core.Features.Auth.Authenticated+User");
            if (userHelper is null && user is null)
                return;

            var hooks = new ReadHooks(
                [
                    .. InterfaceMethods(compilation, "Altinn.App.Core.Features.IDataProcessor", "ProcessDataRead"),
                    .. InterfaceMethods(compilation, "Altinn.App.Core.Features.IAppOptionsProvider", "GetAppOptions"),
                    .. InterfaceMethods(
                        compilation,
                        "Altinn.App.Core.Features.IInstanceAppOptionsProvider",
                        "GetInstanceAppOptions"
                    ),
                ],
                compilation
                    .GetTypeByMetadataName("Altinn.App.Core.Features.DataProcessing.GenericDataProcessor`1")
                    ?.GetMembers("ProcessDataRead")
                    .OfType<IMethodSymbol>()
                    .Where(method => method.IsAbstract)
                    .ToList()
                    ?? []
            );

            if (userHelper is not null)
            {
                startContext.RegisterOperationAction(
                    context => AnalyzeInvocation(context, userHelper, hooks),
                    OperationKind.Invocation
                );
            }

            if (user is not null)
            {
                startContext.RegisterOperationAction(
                    context => AnalyzeConversion(context, user, hooks),
                    OperationKind.Conversion
                );
            }
        });
    }

    private static IEnumerable<IMethodSymbol> InterfaceMethods(Compilation compilation, string type, string name) =>
        compilation.GetTypeByMetadataName(type)?.GetMembers(name).OfType<IMethodSymbol>() ?? [];

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol userHelper,
        ReadHooks hooks
    )
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (
            invocation.TargetMethod.Name != "GetUserContext"
            || !_comparer.Equals(invocation.TargetMethod.ContainingType, userHelper)
            || hooks.Find(context.ContainingSymbol) is not { } hook
        )
            return;

        context.ReportDiagnostic(
            Diagnostic.Create(
                Diagnostics.Authorization.ReadHookRequiresUser,
                invocation.Syntax.GetLocation(),
                Describe(hook),
                "calls UserHelper.GetUserContext"
            )
        );
    }

    private static void AnalyzeConversion(OperationAnalysisContext context, INamedTypeSymbol user, ReadHooks hooks)
    {
        var conversion = (IConversionOperation)context.Operation;
        if (
            conversion.IsImplicit
            || conversion.IsTryCast
            || !_comparer.Equals(conversion.Type, user)
            || _comparer.Equals(conversion.Operand.Type, user)
            || hooks.Find(context.ContainingSymbol) is not { } hook
        )
            return;

        context.ReportDiagnostic(
            Diagnostic.Create(
                Diagnostics.Authorization.ReadHookRequiresUser,
                conversion.Syntax.GetLocation(),
                Describe(hook),
                "casts the caller to Authenticated.User"
            )
        );
    }

    private static string Describe(IMethodSymbol method) => $"'{method.ContainingType.Name}.{method.Name}'";

    /// <summary>The read hooks: interface methods an app implements, and abstract methods it overrides.</summary>
    private sealed class ReadHooks(List<IMethodSymbol> interfaceMethods, List<IMethodSymbol> abstractMethods)
    {
        /// <summary>
        /// The read hook that <paramref name="symbol"/> is, or is a lambda or local function inside, or null.
        /// </summary>
        internal IMethodSymbol? Find(ISymbol symbol)
        {
            while (symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
            {
                symbol = symbol.ContainingSymbol;
            }

            if (symbol is not IMethodSymbol method || method.ContainingType is not { } type)
                return null;

            // An override of a base class method that implements the interface runs in its place.
            foreach (var interfaceMethod in interfaceMethods)
            {
                var implementation = type.FindImplementationForInterfaceMember(interfaceMethod);
                for (var current = method; current is not null; current = current.OverriddenMethod)
                {
                    if (
                        _comparer.Equals(implementation, current)
                        || _comparer.Equals(implementation, current.OriginalDefinition)
                    )
                        return method;
                }
            }

            for (
                var overridden = method.OverriddenMethod;
                overridden is not null;
                overridden = overridden.OverriddenMethod
            )
            {
                foreach (var abstractMethod in abstractMethods)
                {
                    if (_comparer.Equals(overridden.OriginalDefinition, abstractMethod.OriginalDefinition))
                        return method;
                }
            }

            return null;
        }
    }
}
