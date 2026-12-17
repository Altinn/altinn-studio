using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Auto-migration for the Altinn.App service classes that are internal in v9, where an app only repeats what the
/// libraries do: it registers the library's implementation for the library's interface again, or reaches the service
/// through the class where the interface would do. The registration is removed and the class is replaced by the
/// interface, so the app gets the implementation the libraries register, which is the class it named.
/// </summary>
/// <remarks>
/// <p>A class is migrated only when every reference to it in the app can be, so a class is either gone from the app
/// afterwards or reported in full by <see cref="InternalizedServiceTypeDetector"/>, never half of each. That needs
/// the app's v8 compilation; without one nothing is rewritten.</p>
/// <p>A reference can be migrated when it is the type of a field, local, parameter, property or return value, the
/// type argument of <c>GetRequiredService</c>, or of <c>GetService</c> when the app registers the class by itself,
/// or a registration that stands alone as a statement and passes no factory or instance: the class for its own
/// interface, or the class by itself. Anything else names the class in a way an interface cannot stand in for,
/// such as <c>new</c>, a base list, a cast or <c>typeof</c>.</p>
/// <p>A registration is removed only when it gives the class the lifetime the libraries give it. With another
/// lifetime it can be the one that decides how long the service lives, as it is when the app registers before the
/// libraries do, and the app has to choose what replaces it.</p>
/// <p>The libraries give each of their HTTP client classes a client named after its interface. An app that registers
/// such a class with <c>AddTransient</c> gives it the client without a name instead, so that registration stays when
/// the app registers an HTTP client of its own or gives either of the two clients settings.</p>
/// <p>Every value of the class must also be used as the interface allows: only members that implement the interface
/// with the same parameter names and defaults, and handed on only where the interface is accepted, no type
/// parameter is inferred from it and no other overload could take it. The rewritten source must then bind against
/// the v8 packages without a new error, which catches what the rules above do not foresee.</p>
/// <p>The app must not provide the interface itself. If one of its types implements the interface, or it registers
/// the interface in any other way, the interface may resolve to something other than the class, and a wrapper that
/// took the class would be handed itself. Such an app keeps the report.</p>
/// <p>The list holds the classes the libraries register for their interface in v9 under the name the interface had
/// in v8, so the interface resolves to the class. <c>ProfileClient</c> is not in it: <c>IProfileClient</c> resolves
/// to a client that caches user profiles, where code that took the class read a fresh one each time.</p>
/// </remarks>
internal sealed partial class InternalizedServiceTypeMigration
{
    /// <param name="Class">The class that is internal in v9.</param>
    /// <param name="Interface">The interface the libraries register the class for.</param>
    /// <param name="Singleton">
    /// Whether the libraries register the class as a singleton. They register the others to be created each time one
    /// is resolved.
    /// </param>
    private sealed record ServiceType(string Class, string Interface, bool Singleton = false)
    {
        public string ClassName { get; } = Class[(Class.LastIndexOf('.') + 1)..];

        public string InterfaceName { get; } = Interface[(Interface.LastIndexOf('.') + 1)..];

        /// <summary>
        /// Whether the libraries register the class with <c>AddHttpClient</c>, as they do every class in the clients
        /// namespace. The class then gets an HTTP client named after its interface.
        /// </summary>
        public bool TypedClient { get; } = Class.StartsWith(ClientsNamespace + ".", StringComparison.Ordinal);
    }

    private const string ClientsNamespace = "Altinn.App.Core.Infrastructure.Clients";

    private static readonly ServiceType[] _serviceTypes =
    [
        new(
            "Altinn.App.Core.Implementation.AppResourcesSI",
            "Altinn.App.Core.Internal.App.IAppResources",
            Singleton: true
        ),
        new(ClientsNamespace + ".Register.AltinnPartyClient", "Altinn.App.Core.Internal.Registers.IAltinnPartyClient"),
        new("Altinn.App.Core.Internal.App.AppMetadata", "Altinn.App.Core.Internal.App.IAppMetadata", Singleton: true),
        new(
            "Altinn.App.Core.Features.Options.AppOptionsFileHandler",
            "Altinn.App.Core.Features.Options.IAppOptionsFileHandler"
        ),
        new(
            "Altinn.App.Core.Features.Options.AppOptionsService",
            "Altinn.App.Core.Features.Options.IAppOptionsService"
        ),
        new(ClientsNamespace + ".Storage.ApplicationClient", "Altinn.App.Core.Internal.App.IApplicationClient"),
        new(
            ClientsNamespace + ".Authentication.AuthenticationClient",
            "Altinn.App.Core.Internal.Auth.IAuthenticationClient"
        ),
        new(
            ClientsNamespace + ".Authorization.AuthorizationClient",
            "Altinn.App.Core.Internal.Auth.IAuthorizationClient"
        ),
        new(
            "Altinn.App.Core.Internal.Auth.AuthorizationService",
            "Altinn.App.Core.Internal.Auth.IAuthorizationService"
        ),
        new(ClientsNamespace + ".Storage.DataClient", "Altinn.App.Core.Internal.Data.IDataClient"),
        new(
            "Altinn.App.Core.Features.DataLists.DataListsService",
            "Altinn.App.Core.Features.DataLists.IDataListsService"
        ),
        new("Altinn.App.Core.Internal.AppModel.DefaultAppModel", "Altinn.App.Core.Internal.AppModel.IAppModel"),
        new(ClientsNamespace + ".Events.EventsClient", "Altinn.App.Core.Internal.Events.IEventsClient"),
        new(
            "Altinn.App.Core.Features.ExternalApi.ExternalApiService",
            "Altinn.App.Core.Features.ExternalApi.IExternalApiService"
        ),
        new(
            "Altinn.App.Core.Internal.Validation.FileValidationService",
            "Altinn.App.Core.Internal.Validation.IFileValidationService"
        ),
        new(
            "Altinn.App.Core.Internal.Validation.FileValidatorFactory",
            "Altinn.App.Core.Internal.Validation.IFileValidatorFactory"
        ),
        new(ClientsNamespace + ".Storage.InstanceClient", "Altinn.App.Core.Internal.Instances.IInstanceClient"),
        new(
            ClientsNamespace + ".Storage.InstanceEventClient",
            "Altinn.App.Core.Internal.Instances.IInstanceEventClient"
        ),
        new(
            "Altinn.App.Core.Internal.Expressions.LayoutEvaluatorStateInitializer",
            "Altinn.App.Core.Internal.Expressions.ILayoutEvaluatorStateInitializer"
        ),
        new("Altinn.App.Core.Internal.Pdf.PdfService", "Altinn.App.Core.Internal.Pdf.IPdfService"),
        new(ClientsNamespace + ".Register.PersonClient", "Altinn.App.Core.Internal.Registers.IPersonClient"),
        new("Altinn.App.Core.Implementation.PrefillSI", "Altinn.App.Core.Internal.Prefill.IPrefill"),
        new(ClientsNamespace + ".Storage.ProcessClient", "Altinn.App.Core.Internal.Process.IProcessClient"),
        new("Altinn.App.Core.Internal.Process.ProcessNavigator", "Altinn.App.Core.Internal.Process.IProcessNavigator"),
        new(
            "Altinn.App.Core.Internal.Process.ProcessReader",
            "Altinn.App.Core.Internal.Process.IProcessReader",
            Singleton: true
        ),
        new(ClientsNamespace + ".Register.RegisterERClient", "Altinn.App.Core.Internal.Registers.IOrganizationClient"),
        new(ClientsNamespace + ".Storage.SignClient", "Altinn.App.Core.Internal.Sign.ISignClient"),
        new("Altinn.App.Core.Implementation.UserTokenProvider", "Altinn.App.Core.Internal.Auth.IUserTokenProvider"),
        new(
            "Altinn.App.Core.Internal.Validation.ValidationService",
            "Altinn.App.Core.Internal.Validation.IValidationService"
        ),
        new(
            "Altinn.App.Core.Internal.Validation.ValidatorFactory",
            "Altinn.App.Core.Internal.Validation.IValidatorFactory"
        ),
    ];

    /// <summary>
    /// The registration methods a removable registration can call, and whether each registers a singleton. The
    /// libraries register no listed class as scoped.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, bool> _registersSingleton = new Dictionary<string, bool>(
        StringComparer.Ordinal
    )
    {
        ["AddTransient"] = false,
        ["TryAddTransient"] = false,
        ["AddHttpClient"] = false,
        ["AddSingleton"] = true,
        ["TryAddSingleton"] = true,
    };

    private static readonly IReadOnlySet<string> _resolutionMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "GetService",
        "GetRequiredService",
    };

    /// <summary>
    /// The classes that declare the registration and resolution methods the rule knows.
    /// </summary>
    private static readonly IReadOnlySet<string> _dependencyInjectionTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions",
        "Microsoft.Extensions.DependencyInjection.HttpClientFactoryServiceCollectionExtensions",
    };

    private sealed record ServiceCall(
        string Method,
        TypeArgumentListSyntax TypeArguments,
        InvocationExpressionSyntax Invocation
    );

    private sealed record Plan(
        ServiceType Type,
        IReadOnlyList<(ScannedCSharpFile File, TypeSyntax Node)> Retypes,
        IReadOnlyList<(ScannedCSharpFile File, ExpressionStatementSyntax Statement)> Removals
    );

    private readonly CSharpSourceScanner _scanner;

    public InternalizedServiceTypeMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate(CancellationToken cancellationToken)
    {
        var retyped = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var removed = new List<(CSharpLocation Location, string Symbol, string Message)>();

        foreach (var type in _serviceTypes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PlanFor(type, cancellationToken) is { } plan)
            {
                Apply(plan, retyped, removed);
            }
        }

        var findings = new List<UpgradeFinding>();
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.useServiceInterface",
            "Replaced Altinn.App service classes that are internal in v9 with the interface each implements. The "
                + "code used only what the interface offers, and the libraries register the class for it. Rewrites:",
            retyped
        );
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.removeServiceRegistration",
            "Removed registrations of Altinn.App service classes that are internal in v9. The libraries register "
                + "each of them for its interface themselves. Removed:",
            removed
        );
        return new MigrationResult(findings: findings);
    }

    private Plan? PlanFor(ServiceType type, CancellationToken cancellationToken)
    {
        var files = _scanner.Files;
        var naming = files.Where(file => Names(file.Root, type.ClassName)).ToList();
        if (
            naming.Count == 0
            || naming.Any(static file => file.SemanticModel is null)
            || files.Any(file => NamesInDisabledCode(file.Root, type))
        )
        {
            return null;
        }

        var compilation = naming[0].SemanticModel?.Compilation;
        if (
            compilation?.GetTypeByMetadataName(type.Class) is not { } service
            || !CSharpSemanticQueries.IsAltinnAppSymbol(service)
            || service.AllInterfaces.FirstOrDefault(candidate => candidate.ToDisplayString() == type.Interface)
                is not { } contract
        )
        {
            return null;
        }

        var outside = RootsOutsideTheScannedFiles(compilation, cancellationToken);
        if (outside.Any(root => Names(root, type.ClassName) || NamesInDisabledCode(root, type)))
        {
            return null;
        }

        var takesTheUnnamedHttpClient = false;
        var looksUpTheClassOptionally = false;
        var registersTheClassByItself = false;
        var retypes = new List<(ScannedCSharpFile File, TypeSyntax Node)>();
        var removals = new List<(ScannedCSharpFile File, ExpressionStatementSyntax Statement)>();
        foreach (var file in naming)
        {
            var model = file.SemanticModel;
            if (model is null)
            {
                return null;
            }

            foreach (var name in file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Identifier.ValueText != type.ClassName)
                {
                    continue;
                }

                var info = model.GetSymbolInfo(name, cancellationToken);
                if (!Refers(info.Symbol, service))
                {
                    if (info.CandidateSymbols.Any(candidate => Refers(candidate, service)))
                    {
                        return null;
                    }

                    continue;
                }

                var node = OutermostName(name);
                if (IsParameterOfAnOverload(node, model, cancellationToken))
                {
                    return null;
                }

                var call = ServiceCallOf(node, model, cancellationToken);
                if (IsDeclaredType(node) || IsResolvedService(call))
                {
                    retypes.Add((file, node));
                    looksUpTheClassOptionally |= call is { Method: "GetService" };
                }
                else if (RemovableRegistration(call, node, type, model, contract, cancellationToken) is { } statement)
                {
                    removals.Add((file, statement));
                    takesTheUnnamedHttpClient |= type.TypedClient && call is { Method: not "AddHttpClient" };
                    registersTheClassByItself |= call is { TypeArguments.Arguments.Count: 1 };
                }
                else
                {
                    return null;
                }
            }
        }

        if (retypes.Count == 0 && removals.Count == 0)
        {
            return null;
        }

        // A class the app does not register by itself is not found by `GetService`, where the interface would be.
        if (looksUpTheClassOptionally && !registersTheClassByItself)
        {
            return null;
        }

        var removedStatements = removals.Select(static removal => removal.Statement).ToHashSet();
        var sources = files
            .Select(static file => (Root: (SyntaxNode)file.Root, Model: file.SemanticModel))
            .Concat(
                outside.Select(root =>
                    (Root: root, Model: (SemanticModel?)compilation.GetSemanticModel(root.SyntaxTree))
                )
            );
        foreach (var (root, model) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model is null)
            {
                continue;
            }

            if (
                AppProvidesContract(root, model, contract, removedStatements, cancellationToken)
                || !UsesOnlyContract(root, model, service, contract, cancellationToken)
                || (
                    takesTheUnnamedHttpClient && SetsUpTheHttpClient(root, model, type.InterfaceName, cancellationToken)
                )
            )
            {
                return null;
            }
        }

        return new Plan(type, retypes, removals);
    }

    private void Apply(
        Plan plan,
        List<(CSharpLocation Location, string Symbol, string Message)> retyped,
        List<(CSharpLocation Location, string Symbol, string Message)> removed
    )
    {
        var type = plan.Type;
        var retypesByFile = plan.Retypes.ToLookup(static edit => edit.File, static edit => edit.Node);
        var removalsByFile = plan.Removals.ToLookup(static edit => edit.File, static edit => edit.Statement);
        var roots = new Dictionary<ScannedCSharpFile, CompilationUnitSyntax>();
        var retypedHere = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var removedHere = new List<(CSharpLocation Location, string Symbol, string Message)>();

        foreach (var file in retypesByFile.Select(static group => group.Key).Union(removalsByFile.Select(g => g.Key)))
        {
            var retypes = retypesByFile[file].ToList();
            var removals = removalsByFile[file].ToList();
            var root = file.Root.TrackNodes(retypes.Concat<SyntaxNode>(removals));

            foreach (var node in retypes)
            {
                var site = file.At(node);
                retypedHere.Add((site, type.ClassName, $"{site.Format()}: {type.ClassName} -> {type.InterfaceName}"));
                var current = root.GetCurrentNode(node) ?? throw new InvalidOperationException("Lost a type reference");
                root = root.ReplaceNode(
                    current,
                    GeneratedTypeReferenceFinalizer.Reference(type.Interface).WithTriviaFrom(current)
                );
            }

            if (removals.Count > 0)
            {
                foreach (var statement in removals)
                {
                    var site = file.At(statement);
                    var call = statement.Expression.WithoutTrivia().NormalizeWhitespace().ToFullString();
                    removedHere.Add((site, type.ClassName, $"{site.Format()}: {call}"));
                }

                var current = removals
                    .Select(statement =>
                        root.GetCurrentNode(statement) ?? throw new InvalidOperationException("Lost a registration")
                    )
                    .Select(static statement => statement.Parent as GlobalStatementSyntax ?? (SyntaxNode)statement)
                    .ToList();
                root = SyntaxEditing.RemoveLines(root, current);
            }

            roots[file] = root;
        }

        if (IntroducesErrors(roots))
        {
            return;
        }

        // A file in another encoding than UTF-8 takes ASCII edits only. The scanner reports the files it refuses,
        // and the class keeps its report.
        var refused = roots
            .Where(static edit => !edit.Key.IsUtf8 && !AsciiSourceEdits.TryRewrite(edit.Key, edit.Value, out _))
            .ToList();
        if (refused.Count > 0)
        {
            foreach (var (file, root) in refused)
            {
                _scanner.Update(file, root);
            }

            return;
        }

        foreach (var (file, root) in roots)
        {
            _scanner.Update(file, root);
        }

        retyped.AddRange(retypedHere);
        removed.AddRange(removedHere);
    }

    /// <summary>
    /// Whether the rewritten files give the app's v8 compilation an error it did not have. The interface is public in
    /// v8 too, so a rewrite that is right there binds as before.
    /// </summary>
    private static bool IntroducesErrors(IReadOnlyDictionary<ScannedCSharpFile, CompilationUnitSyntax> roots)
    {
        var compilation = roots.Keys.First().SemanticModel?.Compilation;
        if (compilation is null)
        {
            return true;
        }

        var candidate = compilation;
        foreach (var (file, root) in roots)
        {
            var tree = file.Root.SyntaxTree;
            candidate = candidate.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(root, tree.Options));
        }

        var before = Errors(compilation);
        return Errors(candidate).Any(error => error.Value > before.GetValueOrDefault(error.Key));
    }

    private static Dictionary<(string Id, string Message), int> Errors(Compilation compilation) =>
        compilation
            .GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .GroupBy(static diagnostic => (diagnostic.Id, diagnostic.GetMessage(CultureInfo.InvariantCulture)))
            .ToDictionary(static group => group.Key, static group => group.Count());

    private static bool Names(SyntaxNode root, string className) => root.DescendantTokens().Any(IsNamed(className));

    private static Func<SyntaxToken, bool> IsNamed(string className) =>
        token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == className;

    /// <summary>
    /// Whether the class or its interface is named in code a preprocessor directive leaves out, which the
    /// compilation cannot check. The text is searched as it stands, because a name inside an interpolated string is
    /// no token of its own there.
    /// </summary>
    private static bool NamesInDisabledCode(SyntaxNode root, ServiceType type) =>
        root.DescendantTrivia(descendIntoTrivia: true)
            .Where(static trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
            .Select(static trivia => UnicodeEscape().Replace(trivia.ToString(), Unescaped))
            .Any(text =>
                text.Contains(type.ClassName, StringComparison.Ordinal)
                || text.Contains(type.InterfaceName, StringComparison.Ordinal)
            );

    [GeneratedRegex(@"\\(?:u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8})")]
    private static partial Regex UnicodeEscape();

    private static string Unescaped(Match escape)
    {
        var code = uint.Parse(escape.ValueSpan[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return code is > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) ? escape.Value : char.ConvertFromUtf32((int)code);
    }

    /// <summary>
    /// The files the app compiles that the scanner does not hold, such as one linked in from outside the app folder.
    /// The rule cannot rewrite them, so what they hold can only stop a rewrite.
    /// </summary>
    private List<SyntaxNode> RootsOutsideTheScannedFiles(Compilation compilation, CancellationToken cancellationToken)
    {
        var scanned = _scanner
            .Files.Select(static file => file.SemanticModel?.SyntaxTree)
            .OfType<SyntaxTree>()
            .ToHashSet();
        return compilation
            .SyntaxTrees.Where(tree => !scanned.Contains(tree))
            .Select(tree => tree.GetRoot(cancellationToken))
            .ToList();
    }

    /// <summary>
    /// Whether the symbol is the class or one of its constructors, which is what the name in a <c>new</c> expression
    /// can bind to.
    /// </summary>
    private static bool Refers(ISymbol? symbol, INamedTypeSymbol service) =>
        SymbolEqualityComparer.Default.Equals(symbol, service)
        || (
            symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
            && SymbolEqualityComparer.Default.Equals(constructor.ContainingType, service)
        );

    /// <summary>
    /// The whole name the identifier ends, such as <c>global::Altinn.App.Core.Internal.Pdf.PdfService</c>.
    /// </summary>
    private static TypeSyntax OutermostName(SimpleNameSyntax name)
    {
        TypeSyntax current = name;
        while (
            (current.Parent is QualifiedNameSyntax qualified && qualified.Right == current)
            || (current.Parent is AliasQualifiedNameSyntax alias && alias.Name == current)
        )
        {
            current = (TypeSyntax)current.Parent;
        }

        return current;
    }

    private static bool IsDeclaredType(TypeSyntax node)
    {
        TypeSyntax declared = node.Parent is NullableTypeSyntax nullable ? nullable : node;
        return declared.Parent switch
        {
            VariableDeclarationSyntax variable => variable.Type == declared,
            ParameterSyntax parameter => parameter.Type == declared,
            PropertyDeclarationSyntax property => property.Type == declared,
            MethodDeclarationSyntax method => method.ReturnType == declared,
            LocalFunctionStatementSyntax function => function.ReturnType == declared,
            _ => false,
        };
    }

    /// <summary>
    /// Whether the type is that of a parameter of a method that shares its name with another where it is declared.
    /// With the interface in place of the class, a call to either can pick the other one without an error.
    /// </summary>
    private static bool IsParameterOfAnOverload(
        TypeSyntax node,
        SemanticModel model,
        CancellationToken cancellationToken
    )
    {
        TypeSyntax declared = node.Parent is NullableTypeSyntax nullable ? nullable : node;
        return declared.Parent is ParameterSyntax parameter
            && model.GetDeclaredSymbol(parameter, cancellationToken)?.ContainingSymbol
                is IMethodSymbol { MethodKind: not (MethodKind.LocalFunction or MethodKind.AnonymousFunction) } method
            && method.ContainingType.GetMembers(method.Name).Count(static member => !member.IsImplicitlyDeclared) > 1;
    }

    private static InvocationExpressionSyntax? InvocationOf(GenericNameSyntax generic)
    {
        ExpressionSyntax called = generic.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == generic => access,
            MemberBindingExpressionSyntax binding when binding.Name == generic => binding,
            _ => generic,
        };
        return called.Parent is InvocationExpressionSyntax invocation && invocation.Expression == called
            ? invocation
            : null;
    }

    /// <summary>
    /// The dependency injection call the type is a type argument of, if it is one.
    /// </summary>
    private static ServiceCall? ServiceCallOf(TypeSyntax node, SemanticModel model, CancellationToken cancellationToken)
    {
        if (
            node.Parent is not TypeArgumentListSyntax { Parent: GenericNameSyntax generic } arguments
            || InvocationOf(generic) is not { } invocation
            || model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method
            || !IsDependencyInjectionMethod(method)
        )
        {
            return null;
        }

        return new ServiceCall(generic.Identifier.ValueText, arguments, invocation);
    }

    private static bool IsDependencyInjectionMethod(IMethodSymbol method) =>
        _dependencyInjectionTypes.Contains((method.ReducedFrom ?? method).ContainingType.ToDisplayString());

    private static bool IsResolvedService(ServiceCall? call) =>
        call is { TypeArguments.Arguments.Count: 1 } && _resolutionMethods.Contains(call.Method);

    /// <summary>
    /// The statement to remove, if the call registers only what the libraries register and nothing else rides on it.
    /// </summary>
    private static ExpressionStatementSyntax? RemovableRegistration(
        ServiceCall? call,
        TypeSyntax service,
        ServiceType type,
        SemanticModel model,
        INamedTypeSymbol contract,
        CancellationToken cancellationToken
    ) =>
        call is not null
        && _registersSingleton.TryGetValue(call.Method, out var singleton)
        && singleton == type.Singleton
        && call.Invocation.ArgumentList.Arguments.Count == 0
        && call.Invocation.Parent
            is ExpressionStatementSyntax { Parent: BlockSyntax or GlobalStatementSyntax } statement
        && IsCalledOnTheLibrariesCollection(call.Invocation, model, cancellationToken)
        && RegistersOnlyTheService(call, service, model, contract, cancellationToken)
            ? statement
            : null;

    /// <summary>
    /// Whether the registration is called on the service collection itself, and that collection is handed to the
    /// code: a parameter, as in <c>RegisterCustomAppServices</c>, or a property, as in <c>builder.Services</c>. One
    /// that continues a chain of calls shares its statement with them, and removing the statement would remove the
    /// app's own registrations too. A variable can hold a collection the app created, where the libraries register
    /// nothing, and is not followed to where its value comes from.
    /// </summary>
    private static bool IsCalledOnTheLibrariesCollection(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        CancellationToken cancellationToken
    ) =>
        invocation.Expression is MemberAccessExpressionSyntax { Expression: var collection }
        && !collection.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any()
        && model.GetSymbolInfo(collection, cancellationToken).Symbol is IParameterSymbol or IPropertySymbol;

    /// <summary>
    /// Whether the registration is the class by itself or the class for its own interface, which is what the
    /// libraries register. A typed HTTP client registered by itself is neither: it is named after the class, where
    /// the libraries name theirs after the interface, so settings the app gives the class's name would stop applying.
    /// </summary>
    private static bool RegistersOnlyTheService(
        ServiceCall call,
        TypeSyntax service,
        SemanticModel model,
        INamedTypeSymbol contract,
        CancellationToken cancellationToken
    )
    {
        var arguments = call.TypeArguments.Arguments;
        return arguments.Count switch
        {
            1 => call.Method != "AddHttpClient",
            2 => arguments[1] == service
                && SymbolEqualityComparer.Default.Equals(
                    model.GetSymbolInfo(arguments[0], cancellationToken).Symbol,
                    contract
                ),
            _ => false,
        };
    }

    /// <summary>
    /// Whether the app can make the interface resolve to something other than the class: a type of its own that
    /// implements the interface, or a registration of the interface other than the ones being removed. Code that
    /// enumerates the interface's registrations counts too: it gets every registration, not only the one that wins.
    /// So does code that takes them all as an <c>IEnumerable</c>, and an alias for the interface, since uses under
    /// the alias are not followed.
    /// </summary>
    private static bool AppProvidesContract(
        SyntaxNode root,
        SemanticModel model,
        INamedTypeSymbol contract,
        IReadOnlySet<ExpressionStatementSyntax> removedStatements,
        CancellationToken cancellationToken
    )
    {
        foreach (var declaration in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            if (
                model.GetDeclaredSymbol(declaration, cancellationToken) is { } declared
                && declared.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default)
            )
            {
                return true;
            }
        }

        foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            if (
                name.Identifier.ValueText != contract.Name
                || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name, cancellationToken).Symbol, contract)
            )
            {
                continue;
            }

            var node = OutermostName(name);
            if (
                node.Parent
                is TypeOfExpressionSyntax
                    or UsingDirectiveSyntax { Alias: not null }
                    or TypeArgumentListSyntax { Parent: GenericNameSyntax { Identifier.ValueText: "IEnumerable" } }
            )
            {
                return true;
            }

            if (
                node.Parent is TypeArgumentListSyntax { Parent: GenericNameSyntax generic }
                && InvocationOf(generic) is { } invocation
                && !_resolutionMethods.Contains(generic.Identifier.ValueText)
                && !(invocation.Parent is ExpressionStatementSyntax statement && removedStatements.Contains(statement))
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the file gives the class another HTTP client when the app registers the class itself than when the
    /// libraries do. The app's registration gives it the client in the container, which is the one without a name
    /// unless the app registers its own. The libraries' gives it the client named after the interface. They differ
    /// when the app registers an HTTP client, or gives either of the two names settings.
    /// </summary>
    private static bool SetsUpTheHttpClient(
        SyntaxNode root,
        SemanticModel model,
        string interfaceName,
        CancellationToken cancellationToken
    )
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case IdentifierNameSyntax { Identifier.ValueText: "HttpClientFactoryOptions" }:
                case TypeOfExpressionSyntax typeOf
                    when IsHttpClient(model.GetTypeInfo(typeOf.Type, cancellationToken).Type):
                case InvocationExpressionSyntax invocation
                    when model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method
                        && (
                            (method.TypeArguments.Any(IsHttpClient) && !_resolutionMethods.Contains(method.Name))
                            || (
                                method.Name == "AddHttpClient"
                                && MayNameTheClient(model, invocation, interfaceName, cancellationToken)
                            )
                        ):
                    return true;
            }
        }

        return false;
    }

    private static bool IsHttpClient(ITypeSymbol? type) =>
        type is { Name: "HttpClient" } && type.ContainingNamespace?.ToDisplayString() == "System.Net.Http";

    /// <summary>
    /// Whether the call takes a client name that can be one of the two the class gets: the empty name, the
    /// interface's name, or a name that is not a constant.
    /// </summary>
    private static bool MayNameTheClient(
        SemanticModel model,
        InvocationExpressionSyntax invocation,
        string interfaceName,
        CancellationToken cancellationToken
    ) =>
        model.GetOperation(invocation, cancellationToken) is IInvocationOperation operation
        && operation.Arguments.Any(argument =>
            argument.Parameter is { Name: "name", Type.SpecialType: SpecialType.System_String }
            && (
                argument.Value.ConstantValue is not { HasValue: true, Value: string { Length: > 0 } name }
                || name == interfaceName
            )
        );

    /// <summary>
    /// Whether every value of the class in the file is used in a way the interface allows.
    /// </summary>
    private static bool UsesOnlyContract(
        SyntaxNode root,
        SemanticModel model,
        INamedTypeSymbol service,
        INamedTypeSymbol contract,
        CancellationToken cancellationToken
    )
    {
        foreach (var expression in root.DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (
                !SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(expression, cancellationToken).Type, service)
                || model.GetSymbolInfo(expression, cancellationToken).Symbol is ITypeSymbol
            )
            {
                continue;
            }

            if (!IsContractUse(expression, model, service, contract, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsContractUse(
        ExpressionSyntax expression,
        SemanticModel model,
        INamedTypeSymbol service,
        INamedTypeSymbol contract,
        CancellationToken cancellationToken
    )
    {
        switch (expression.Parent)
        {
            // The name half of `this._client`: the whole access is a value of the class too, and is checked as one.
            case MemberAccessExpressionSyntax access when access.Name == expression:
            case ParenthesizedExpressionSyntax:
            // An assignment whose value nothing reads.
            case ExpressionStatementSyntax:
            case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }:
            case BinaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.CoalesceExpression
                    or (int)SyntaxKind.EqualsExpression
                    or (int)SyntaxKind.NotEqualsExpression
            }:
            case IsPatternExpressionSyntax
            {
                Pattern: ConstantPatternSyntax or UnaryPatternSyntax { Pattern: ConstantPatternSyntax }
            }:
                return true;
            case ConditionalExpressionSyntax conditional:
                return conditional.Condition != expression;
            case MemberAccessExpressionSyntax access when access.Expression == expression:
                return access.IsKind(SyntaxKind.SimpleMemberAccessExpression)
                    && IsContractMember(
                        model.GetSymbolInfo(access, cancellationToken).Symbol,
                        model.Compilation,
                        service,
                        contract
                    );
            case AssignmentExpressionSyntax assignment
                when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    || assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression):
                return assignment.Left == expression
                    || ConvertsAsContract(expression, model, service, contract, cancellationToken);
            case EqualsValueClauseSyntax:
            case ReturnStatementSyntax:
            case ArrowExpressionClauseSyntax:
                return ConvertsAsContract(expression, model, service, contract, cancellationToken);
            case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                when model.GetOperation(call, cancellationToken) is INameOfOperation:
                return true;
            case ArgumentSyntax argument:
                return model.GetOperation(argument, cancellationToken)
                        is IArgumentOperation { Parameter: { } parameter }
                    && AcceptsContract(parameter, model.Compilation, service, contract);
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether the value ends up where the interface fits: somewhere typed with the class, which is retyped with
    /// every other reference, or with a type the interface converts to.
    /// </summary>
    private static bool ConvertsAsContract(
        ExpressionSyntax expression,
        SemanticModel model,
        INamedTypeSymbol service,
        INamedTypeSymbol contract,
        CancellationToken cancellationToken
    ) =>
        model.GetTypeInfo(expression, cancellationToken).ConvertedType is { } target
        && target.TypeKind != TypeKind.TypeParameter
        && (
            SymbolEqualityComparer.Default.Equals(target, service)
            || model.Compilation.ClassifyConversion(contract, target).IsImplicit
        );

    /// <summary>
    /// Whether the parameter takes the interface as it took the class. A type parameter does not: it would be
    /// inferred as the interface where it was the class, which can change what the call does.
    /// </summary>
    private static bool AcceptsContract(
        IParameterSymbol parameter,
        Compilation compilation,
        INamedTypeSymbol service,
        INamedTypeSymbol contract
    )
    {
        var declared = parameter.OriginalDefinition.Type;
        if (declared.TypeKind == TypeKind.TypeParameter)
        {
            return false;
        }

        return SymbolEqualityComparer.Default.Equals(declared, service)
            ? !parameter.DeclaringSyntaxReferences.IsEmpty
            : compilation.ClassifyConversion(contract, declared).IsImplicit;
    }

    /// <summary>
    /// Whether the member reached through the class is there through the interface too, and is called the same way.
    /// </summary>
    private static bool IsContractMember(
        ISymbol? member,
        Compilation compilation,
        INamedTypeSymbol service,
        INamedTypeSymbol contract
    )
    {
        if (member is null)
        {
            return false;
        }

        if (member is IMethodSymbol { ReducedFrom: { } extension })
        {
            return AcceptsContract(extension.Parameters[0], compilation, service, contract);
        }

        var definition = member.OriginalDefinition;
        if (definition.ContainingType?.SpecialType == SpecialType.System_Object)
        {
            return true;
        }

        return contract
            .AllInterfaces.Prepend(contract)
            .SelectMany(owner => owner.GetMembers(member.Name))
            .Any(declared =>
                SymbolEqualityComparer.Default.Equals(
                    service.FindImplementationForInterfaceMember(declared),
                    definition
                ) && IsCalledTheSameWay(declared, definition)
            );
    }

    /// <summary>
    /// Whether a call written for the class's method means the same for the interface's: the same parameter names,
    /// for named arguments, and the same defaults, for the arguments a call leaves out.
    /// </summary>
    private static bool IsCalledTheSameWay(ISymbol declared, ISymbol implementation)
    {
        if (declared is not IMethodSymbol contractMethod || implementation is not IMethodSymbol serviceMethod)
        {
            return true;
        }

        return contractMethod.Parameters.Length == serviceMethod.Parameters.Length
            && contractMethod
                .Parameters.Zip(serviceMethod.Parameters)
                .All(static pair =>
                    pair.First.Name == pair.Second.Name
                    && pair.First.IsParams == pair.Second.IsParams
                    && pair.First.HasExplicitDefaultValue == pair.Second.HasExplicitDefaultValue
                    && (
                        !pair.First.HasExplicitDefaultValue
                        || Equals(pair.First.ExplicitDefaultValue, pair.Second.ExplicitDefaultValue)
                    )
                );
    }
}
