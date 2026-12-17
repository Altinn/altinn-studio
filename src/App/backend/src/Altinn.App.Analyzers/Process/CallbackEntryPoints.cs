namespace Altinn.App.Analyzers.Process;

/// <summary>
/// The members of an app's types that v9 runs in a workflow-engine callback rather than in the user's request: those
/// that implement one of the interface members listed here, and methods that take a <c>StageContext</c>, which are
/// stages of a process task. An interface the compilation does not have is skipped.
/// </summary>
internal sealed class CallbackEntryPoints
{
    // Interfaces by metadata name, with the members that run in a callback, or null for all of them, those of base
    // interfaces included. IProcessExclusiveGateway and IPaymentProcessor are left out: they also run in the user's
    // request.
    private static readonly (string Interface, string[]? Members)[] _interfaces =
    [
        ("Altinn.App.Core.Features.IInstantiationProcessor", ["DataCreation"]),
        ("Altinn.App.Core.Features.Process.IOnTaskStartingHandler", null),
        ("Altinn.App.Core.Features.Process.IOnTaskEndingHandler", null),
        ("Altinn.App.Core.Features.Process.IOnTaskAbandoningHandler", null),
        ("Altinn.App.Core.Features.Process.IOnProcessEndedHandler", null),
        // The stages run in the callback. DefineExecute also runs when the task is queued.
        ("Altinn.App.Core.Features.Process.IServiceTask", null),
        ("Altinn.App.Core.Internal.Process.ProcessTasks.IProcessTask", null),
        ("Altinn.App.Core.Features.Signing.ISigneeProvider", null),
        ("Altinn.App.Core.EFormidling.Interface.IEFormidlingMetadata", null),
        ("Altinn.App.Core.EFormidling.Interface.IEFormidlingReceivers", null),
        // In Altinn.App.Clients.Fiks, which an app may not reference.
        ("Altinn.App.Clients.Fiks.FiksArkiv.IFiksArkivPayloadGenerator", null),
        ("Altinn.App.Clients.Fiks.FiksArkiv.IFiksArkivMessageHandler", null),
    ];

    // Members of the listed interfaces that run at app startup, not in a callback.
    private static readonly string[] _startupOnly = ["ValidateConfiguration"];

    private const string StageContext = "Altinn.App.Core.Features.Process.StageContext";

    /// <summary>
    /// What a method that takes a <c>StageContext</c> runs for, in place of an interface member.
    /// </summary>
    internal const string ProcessStage = "a process stage";

    private static readonly SymbolEqualityComparer _comparer = SymbolEqualityComparer.Default;

    private readonly List<(INamedTypeSymbol Interface, List<IMethodSymbol> Members)> _interfaceMembers;
    private readonly INamedTypeSymbol? _stageContext;

    private CallbackEntryPoints(
        List<(INamedTypeSymbol Interface, List<IMethodSymbol> Members)> interfaceMembers,
        INamedTypeSymbol? stageContext
    )
    {
        _interfaceMembers = interfaceMembers;
        _stageContext = stageContext;
    }

    internal static CallbackEntryPoints Create(Compilation compilation)
    {
        var interfaceMembers = new List<(INamedTypeSymbol, List<IMethodSymbol>)>();
        foreach (var (name, members) in _interfaces)
        {
            if (compilation.GetTypeByMetadataName(name) is not { } type)
                continue;

            // Methods include property accessors, so an implementing accessor is matched like a method.
            var methods = (members is null ? type.AllInterfaces.Add(type) : ImmutableArray.Create(type))
                .SelectMany(declaringType => declaringType.GetMembers())
                .OfType<IMethodSymbol>()
                .Where(method =>
                    !method.IsStatic
                    && (members is null || members.Contains(method.Name))
                    && !_startupOnly.Contains(method.Name)
                )
                .ToList();
            interfaceMembers.Add((type, methods));
        }

        return new CallbackEntryPoints(interfaceMembers, compilation.GetTypeByMetadataName(StageContext));
    }

    /// <summary>
    /// The methods of <paramref name="type"/> that are entry points, each with what it runs for: the interface member
    /// as Interface.Member, or <see cref="ProcessStage"/>. Members inherited from a base class are not included.
    /// </summary>
    internal List<(IMethodSymbol Method, string EntryPoint)> Find(INamedTypeSymbol type)
    {
        var found = new List<(IMethodSymbol Method, string EntryPoint)>();
        var methods = type.GetMembers().OfType<IMethodSymbol>().ToList();

        foreach (var (@interface, members) in _interfaceMembers)
        {
            if (!type.AllInterfaces.Contains(@interface, _comparer))
                continue;

            foreach (var member in members)
            {
                if (type.FindImplementationForInterfaceMember(member) is not IMethodSymbol implementation)
                    continue;

                foreach (var method in methods)
                {
                    if (Implements(method, implementation) && !found.Exists(f => _comparer.Equals(f.Method, method)))
                        found.Add((method, $"{@interface.Name}.{(member.AssociatedSymbol ?? member).Name}"));
                }
            }
        }

        if (_stageContext is not null)
        {
            foreach (var method in methods)
            {
                if (
                    method.Parameters.Any(parameter => _comparer.Equals(parameter.Type, _stageContext))
                    && !found.Exists(f => _comparer.Equals(f.Method, method))
                )
                    found.Add((method, ProcessStage));
            }
        }

        return found;
    }

    /// <summary>
    /// The name of the first listed interface <paramref name="type"/> implements, declared or inherited, or null.
    /// </summary>
    internal string? Implemented(INamedTypeSymbol type)
    {
        foreach (var (@interface, _) in _interfaceMembers)
        {
            if (type.AllInterfaces.Contains(@interface, _comparer))
                return @interface.Name;
        }

        return null;
    }

    // The method is the implementation, or overrides it: an override of a base class method that implements the
    // interface runs in its place.
    private static bool Implements(IMethodSymbol method, IMethodSymbol implementation)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            if (
                _comparer.Equals(implementation, current)
                || _comparer.Equals(implementation.OriginalDefinition, current.OriginalDefinition)
            )
                return true;
        }

        return false;
    }
}
