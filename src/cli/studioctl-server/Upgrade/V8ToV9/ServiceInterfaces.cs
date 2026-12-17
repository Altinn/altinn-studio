using System.Globalization;
using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Replaces the service classes of the app library that v9 makes internal with their interface, where an app only
/// repeats what the libraries do: it registers the library's class for the library's interface again, or reaches the
/// service through the class where the interface would do. The registration is removed and the class is replaced by
/// the interface, so the app gets the implementation the libraries register, which is the class it named.
/// </summary>
/// <remarks>
/// <p>A class is replaced only when every reference to it in the app can be, so a class is either gone from the app
/// afterwards or reported in full by <see cref="RemovedServiceApis.ServiceTypes"/>, never half of each. That needs the
/// compiler, so without the project nothing is changed.</p>
/// <p>A reference can be replaced when it is the type of a field, local, parameter, property or return value, the
/// type argument of <c>GetRequiredService</c>, or of <c>GetService</c> when the app registers the class by itself,
/// or a registration that stands alone as a statement and passes no factory or instance: the class for its own
/// interface, or the class by itself. Anything else names the class in a way an interface cannot stand in for, such as
/// <c>new</c>, a base list, a cast or <c>typeof</c>.</p>
/// <p>A registration is removed only when it gives the class the lifetime the libraries give it. With another lifetime
/// it can be the one that decides how long the service lives, as it is when the app registers before the libraries
/// do, and the app has to choose what replaces it.</p>
/// <p>The libraries give each of their HTTP client classes a client named after its interface. An app that registers
/// such a class with <c>AddTransient</c> gives it the client without a name instead, so that registration stays when
/// the app registers an HTTP client of its own or gives either of the two clients settings.</p>
/// <p>Every value of the class must also be used as the interface allows: only members that implement the interface
/// with the same parameter names and defaults, and handed on only where the interface is accepted, no type parameter
/// is inferred from it and no other overload could take it. The changed code must then compile against v8 without a
/// new error, which catches what the checks above do not foresee.</p>
/// <p>The app must not provide the interface itself. If one of its types implements the interface, or it registers the
/// interface in any other way, the interface may resolve to something other than the class, and a wrapper that took
/// the class would be handed itself. Such an app keeps the report.</p>
/// </remarks>
internal sealed partial class ServiceInterfaces : IMigration
{
    private static readonly ServiceType[] _types =
    [
        .. InternalClasses
            .ByName.Select(pair =>
                pair.Value is { Interface: { } contract, Registered: { } lifetime }
                    ? new ServiceType(pair.Value.Namespace + "." + pair.Key, pair.Key, contract, lifetime)
                    : null
            )
            .OfType<ServiceType>(),
    ];

    /// <summary>
    /// The registration methods a removable registration can call, and the lifetime each registers with. The libraries
    /// register no class this replaces as scoped.
    /// </summary>
    private static readonly Dictionary<string, ServiceLifetime> _registrations = new(StringComparer.Ordinal)
    {
        ["AddTransient"] = ServiceLifetime.Transient,
        ["TryAddTransient"] = ServiceLifetime.Transient,
        ["AddHttpClient"] = ServiceLifetime.Transient,
        ["AddSingleton"] = ServiceLifetime.Singleton,
        ["TryAddSingleton"] = ServiceLifetime.Singleton,
    };

    private static readonly HashSet<string> _resolutions = new(StringComparer.Ordinal)
    {
        "GetService",
        "GetRequiredService",
    };

    /// <summary>The classes that declare the registration and resolution methods this knows.</summary>
    private static readonly HashSet<string> _dependencyInjection = new(StringComparer.Ordinal)
    {
        "Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions",
        "Microsoft.Extensions.DependencyInjection.HttpClientFactoryServiceCollectionExtensions",
    };

    public string Id => "csharp.serviceInterfaces";
    public string Name => "Internal service classes";
    public string CleanMessage => "No internal service classes that can be replaced by their interface";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            if (files.Select(file => file.Semantics?.Compilation).OfType<Compilation>().FirstOrDefault() is not { } v8)
                return;
            var app = new App(files, v8, run.Token);
            var plans = _types.Select(app.PlanFor).OfType<Plan>().ToList();
            if (plans.Count == 0)
                return;

            var names = CSharpNames.Of(files.Select(file => file.Root));
            var roots = files.ToDictionary(
                file => file,
                file =>
                    file.Root.TrackNodes(
                        plans.SelectMany(plan =>
                            plan.Retypes.Where(edit => edit.File == file)
                                .Select(edit => (SyntaxNode)edit.Node)
                                .Concat(plan.Removals.Where(edit => edit.File == file).Select(edit => edit.Statement))
                        )
                    )
            );
            var trees = files
                .Where(file => file.Semantics is not null)
                .ToDictionary(file => file, file => file.Root.SyntaxTree);
            var compiled = v8;
            Dictionary<(string Id, string Message), int>? fullErrors = null;
            var changed = new HashSet<CSharpFile>();
            foreach (var plan in plans)
            {
                var edited = Edited(plan, roots, names);
                var editedTrees = edited.ToDictionary(
                    pair => pair.Key,
                    pair => trees[pair.Key].WithRootAndOptions(pair.Value, trees[pair.Key].Options)
                );
                var candidate = editedTrees.Aggregate(
                    compiled,
                    (current, pair) => current.ReplaceSyntaxTree(trees[pair.Key], pair.Value)
                );
                // The interface is public in v8 too, so code that is right with it compiles as before.
                if (AffectedTrees(plan, compiled, editedTrees, trees, names) is { } scope)
                {
                    var beforeScope = ErrorsFor(compiled, scope.Before, run.Token);
                    var afterScope = ErrorsFor(candidate, scope.After, run.Token);
                    if (afterScope.Any(error => error.Value > beforeScope.GetValueOrDefault(error.Key)))
                        continue;
                    fullErrors = null;
                }
                else
                {
                    fullErrors ??= Errors(compiled, run.Token);
                    var candidateErrors = Errors(candidate, run.Token);
                    if (candidateErrors.Any(error => error.Value > fullErrors.GetValueOrDefault(error.Key)))
                        continue;
                    fullErrors = candidateErrors;
                }

                compiled = candidate;
                foreach (var (file, root) in edited)
                {
                    roots[file] = root;
                    trees[file] = editedTrees[file];
                    changed.Add(file);
                }
                Report(run, plan);
            }

            foreach (var file in changed)
                file.Replace(roots[file]);
        });
    }

    /// <param name="Class">The full name of the class.</param>
    /// <param name="ClassName">The name of the class.</param>
    /// <param name="Interface">The full name of the interface the libraries register the class for.</param>
    /// <param name="Lifetime">The lifetime they register it with.</param>
    private sealed record ServiceType(string Class, string ClassName, string Interface, ServiceLifetime Lifetime)
    {
        public string InterfaceName { get; } = Interface[(Interface.LastIndexOf('.') + 1)..];

        /// <summary>
        /// Whether the libraries register the class with <c>AddHttpClient</c>. The class then gets an HTTP client named
        /// after its interface.
        /// </summary>
        public bool TypedClient { get; } = Class.StartsWith(InternalClasses.Clients + ".", StringComparison.Ordinal);
    }

    private sealed record ServiceCall(
        string Method,
        TypeArgumentListSyntax TypeArguments,
        InvocationExpressionSyntax Invocation
    );

    private sealed record Plan(
        ServiceType Type,
        List<(CSharpFile File, TypeSyntax Node)> Retypes,
        List<(CSharpFile File, ExpressionStatementSyntax Statement)> Removals
    );

    // The files a plan changes, with the trees it gives them. A registration that is a top-level statement goes with
    // the member that holds it.
    private static Dictionary<CSharpFile, CompilationUnitSyntax> Edited(
        Plan plan,
        Dictionary<CSharpFile, CompilationUnitSyntax> roots,
        CSharpNames names
    )
    {
        var edited = new Dictionary<CSharpFile, CompilationUnitSyntax>();
        foreach (var file in plan.Retypes.Select(edit => edit.File).Union(plan.Removals.Select(edit => edit.File)))
        {
            var root = roots[file];
            var imports = new List<string?>();
            foreach (var (_, node) in plan.Retypes.Where(edit => edit.File == file))
            {
                var written = TypeNames.Written(plan.Type.Interface, node, file.Semantics, names);
                imports.Add(written.Import);
                var current = root.GetCurrentNode(node) ?? throw new InvalidOperationException("A type was lost.");
                root = root.ReplaceNode(current, written.Name.WithTriviaFrom(current));
            }

            var removed = plan
                .Removals.Where(edit => edit.File == file)
                .Select(edit =>
                    root.GetCurrentNode(edit.Statement)
                    ?? throw new InvalidOperationException("A registration was lost.")
                )
                .Select(statement => statement.Parent as GlobalStatementSyntax ?? (SyntaxNode)statement)
                .ToList();
            if (removed.Count > 0)
                root = UnusedPdfFormatters.WithoutLines(root, removed);
            edited[file] = UsingDirectives.Add(root, imports);
        }
        return edited;
    }

    private static void Report(MigrationRun run, Plan plan)
    {
        var type = plan.Type;
        if (plan.Retypes.Count > 0)
            run.Report(
                Finding.Changed(
                    "csharp.rewrite.useServiceInterface",
                    $"Replaced {type.ClassName}, which is internal in v9, with {type.InterfaceName}. The code used only "
                        + "what the interface offers, and the libraries register the class for it.",
                    [.. plan.Retypes.Select(edit => CSharpFile.At(edit.File.Path, edit.Node, type.ClassName))]
                )
            );
        if (plan.Removals.Count > 0)
            run.Report(
                Finding.Changed(
                    "csharp.rewrite.removeServiceRegistration",
                    $"Removed registrations of {type.ClassName}, which is internal in v9. The libraries register it "
                        + $"for {type.InterfaceName} themselves.",
                    [
                        .. plan.Removals.Select(edit =>
                            CSharpFile.At(
                                edit.File.Path,
                                edit.Statement,
                                edit.Statement.Expression.WithoutTrivia().NormalizeWhitespace().ToFullString()
                            )
                        ),
                    ]
                )
            );
    }

    private static Dictionary<(string Id, string Message), int> Errors(
        Compilation compilation,
        CancellationToken token
    ) => CountErrors(compilation.GetDiagnostics(token));

    private static Dictionary<(string Id, string Message), int> ErrorsFor(
        Compilation compilation,
        SyntaxTree[] scope,
        CancellationToken token
    )
    {
        if (scope.Length == 1)
            return CountErrors(compilation.GetSemanticModel(scope[0]).GetDiagnostics(cancellationToken: token));

        var perTree = new System.Collections.Immutable.ImmutableArray<Diagnostic>[scope.Length];
        Parallel.For(
            0,
            scope.Length,
            new ParallelOptions { CancellationToken = token },
            i => perTree[i] = compilation.GetSemanticModel(scope[i]).GetDiagnostics(cancellationToken: token)
        );
        return CountErrors(perTree.SelectMany(static list => list));
    }

    private static Dictionary<(string Id, string Message), int> CountErrors(IEnumerable<Diagnostic> diagnostics)
    {
        var counts = new Dictionary<(string Id, string Message), int>();
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Severity != DiagnosticSeverity.Error)
                continue;
            var key = (diagnostic.Id, diagnostic.GetMessage(CultureInfo.InvariantCulture));
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        return counts;
    }

    /// <summary>
    /// Computes the subset of syntax trees whose compile errors can be affected by <paramref name="plan"/>, or
    /// <c>null</c> to fall back to full compilation diagnostics when any non-local signature change is too general to
    /// narrow safely.
    /// </summary>
    private static (SyntaxTree[] Before, SyntaxTree[] After)? AffectedTrees(
        Plan plan,
        Compilation compiled,
        Dictionary<CSharpFile, SyntaxTree> editedTrees,
        Dictionary<CSharpFile, SyntaxTree> currentTrees,
        CSharpNames names
    )
    {
        var editedOld = new HashSet<SyntaxTree>(editedTrees.Keys.Select(file => currentTrees[file]));
        HashSet<string>? externalNames = null;
        var hasNonPrivateConstructor = false;

        foreach (var (_, node) in plan.Retypes)
        {
            if (IsBodyLocal(node))
                continue;

            var owner = node.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (owner is null or InterfaceDeclarationSyntax)
                return null;

            var member = EnclosingMember(node);
            if (member is null)
                return null;

            if (IsStrictlyPrivate(member, owner))
                continue;

            if (names.HasGlobalAliases)
                return null;

            if (
                member.Modifiers.Any(SyntaxKind.VirtualKeyword)
                || member.Modifiers.Any(SyntaxKind.AbstractKeyword)
                || member.Modifiers.Any(SyntaxKind.OverrideKeyword)
            )
                return null;

            externalNames ??= new HashSet<string>(StringComparer.Ordinal);
            externalNames.Add(owner.Identifier.ValueText);
            switch (member)
            {
                case ConstructorDeclarationSyntax:
                    hasNonPrivateConstructor = true;
                    break;
                case TypeDeclarationSyntax:
                    // Primary constructor parameter on the type declaration itself.
                    hasNonPrivateConstructor = true;
                    break;
                case FieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                        externalNames.Add(variable.Identifier.ValueText);
                    break;
                case PropertyDeclarationSyntax property:
                    externalNames.Add(property.Identifier.ValueText);
                    break;
                case MethodDeclarationSyntax method:
                    externalNames.Add(method.Identifier.ValueText);
                    break;
                default:
                    return null;
            }
        }

        if (externalNames is null)
        {
            return ([.. editedTrees.Keys.Select(file => currentTrees[file])], [.. editedTrees.Values]);
        }

        var beforeList = new List<SyntaxTree>(editedTrees.Count);
        var afterList = new List<SyntaxTree>(editedTrees.Count);
        foreach (var (file, afterTree) in editedTrees)
        {
            beforeList.Add(currentTrees[file]);
            afterList.Add(afterTree);
        }

        foreach (var tree in compiled.SyntaxTrees)
        {
            if (editedOld.Contains(tree))
                continue;
            var index = CSharpFileIndex.Of(tree.GetRoot());
            if (
                index.HasAnyIdentifier(externalNames)
                || index.HasUsingAlias
                || (hasNonPrivateConstructor && index.HasImplicitObjectCreation)
            )
            {
                beforeList.Add(tree);
                afterList.Add(tree);
            }
        }

        return ([.. beforeList], [.. afterList]);
    }

    private static bool IsBodyLocal(TypeSyntax node)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case BlockSyntax:
                case ArrowExpressionClauseSyntax:
                case GlobalStatementSyntax:
                case LocalFunctionStatementSyntax:
                    return true;
                case MemberDeclarationSyntax:
                    return false;
            }
        }
        return false;
    }

    private static MemberDeclarationSyntax? EnclosingMember(TypeSyntax node)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is MemberDeclarationSyntax member)
                return member;
        }
        return null;
    }

    private static bool IsStrictlyPrivate(MemberDeclarationSyntax member, TypeDeclarationSyntax owner)
    {
        if (owner.Modifiers.Any(SyntaxKind.PartialKeyword))
            return false;
        if (member == owner)
            return false;
        if (member.Modifiers.Any(SyntaxKind.PrivateKeyword))
            return !member.Modifiers.Any(SyntaxKind.ProtectedKeyword);
        return !member.Modifiers.Any(SyntaxKind.PublicKeyword)
            && !member.Modifiers.Any(SyntaxKind.InternalKeyword)
            && !member.Modifiers.Any(SyntaxKind.ProtectedKeyword);
    }

    /// <summary>The code of the app as the compiler sees it, and what this can tell from it.</summary>
    private sealed class App
    {
        private readonly IReadOnlyList<CSharpFile> _files;
        private readonly List<(CSharpFile File, SemanticModel Semantics)> _compiled;
        private readonly Compilation _compilation;
        private readonly CancellationToken _token;

        // The code the project compiles that is not among the files of the app, such as a file linked in from outside
        // the app folder. It cannot be changed, so what it has can only stop a change.
        private readonly List<SyntaxNode> _outside;

        public App(IReadOnlyList<CSharpFile> files, Compilation compilation, CancellationToken token)
        {
            _files = files;
            _compiled = [.. new CompiledFiles(files).Compiled];
            _compilation = compilation;
            _token = token;
            var opened = _compiled.Select(file => file.Semantics.SyntaxTree).ToHashSet();
            _outside =
            [
                .. compilation.SyntaxTrees.Where(tree => !opened.Contains(tree)).Select(tree => tree.GetRoot(token)),
            ];
        }

        public Plan? PlanFor(ServiceType type)
        {
            _token.ThrowIfCancellationRequested();
            var naming = _compiled.Where(file => Names(file.File.Root, type.ClassName)).ToList();
            if (
                naming.Count == 0
                || _files.Any(file => file.Semantics is null && Names(file.Root, type.ClassName))
                || _files.Any(file => NamesInDisabledCode(file.Root, type))
            )
                return null;

            if (
                _compilation.GetTypeByMetadataName(type.Class) is not { } service
                || !AppLibrary.Declares(service)
                || service.AllInterfaces.FirstOrDefault(candidate => candidate.ToDisplayString() == type.Interface)
                    is not { } contract
            )
                return null;

            if (_outside.Any(root => Names(root, type.ClassName) || NamesInDisabledCode(root, type)))
                return null;

            bool takesTheUnnamedHttpClient = false;
            bool looksUpTheClassOptionally = false;
            bool registersTheClassByItself = false;
            var retypes = new List<(CSharpFile File, TypeSyntax Node)>();
            var removals = new List<(CSharpFile File, ExpressionStatementSyntax Statement)>();
            foreach (var (file, semantics) in naming)
            {
                foreach (var name in file.Root.DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    if (name.Identifier.ValueText != type.ClassName)
                        continue;

                    var info = semantics.GetSymbolInfo(name, _token);
                    if (!Refers(info.Symbol, service))
                    {
                        if (info.CandidateSymbols.Any(candidate => Refers(candidate, service)))
                            return null;
                        continue;
                    }

                    var node = OutermostName(name);
                    if (IsParameterOfAnOverload(node, semantics, _token))
                        return null;

                    var call = ServiceCallOf(node, semantics, _token);
                    if (IsDeclaredType(node) || IsResolvedService(call))
                    {
                        retypes.Add((file, node));
                        looksUpTheClassOptionally |= call is { Method: "GetService" };
                    }
                    else if (RemovableRegistration(call, node, type, semantics, contract, _token) is { } statement)
                    {
                        removals.Add((file, statement));
                        takesTheUnnamedHttpClient |= type.TypedClient && call is { Method: not "AddHttpClient" };
                        registersTheClassByItself |= call is { TypeArguments.Arguments.Count: 1 };
                    }
                    else
                        return null;
                }
            }

            if (retypes.Count == 0 && removals.Count == 0)
                return null;

            // A class the app does not register by itself is not found by `GetService`, where the interface would be.
            if (looksUpTheClassOptionally && !registersTheClassByItself)
                return null;

            var removedStatements = removals.Select(removal => removal.Statement).ToHashSet();
            var sources = _compiled
                .Select(file => (Root: (SyntaxNode)file.File.Root, file.Semantics))
                .Concat(
                    _outside.Select(root => (Root: root, Semantics: _compilation.GetSemanticModel(root.SyntaxTree)))
                )
                .ToArray();
            var blocked = 0;
            Parallel.ForEach(
                sources,
                new ParallelOptions { CancellationToken = _token },
                (source, state) =>
                {
                    if (Volatile.Read(ref blocked) != 0)
                    {
                        state.Stop();
                        return;
                    }
                    if (
                        ProvidesContract(source.Root, source.Semantics, contract, removedStatements, _token)
                        || !UsesOnlyContract(source.Root, source.Semantics, service, contract, _token)
                        || takesTheUnnamedHttpClient
                            && SetsUpTheHttpClient(source.Root, source.Semantics, type.InterfaceName, _token)
                    )
                    {
                        Volatile.Write(ref blocked, 1);
                        state.Stop();
                    }
                }
            );
            if (blocked != 0)
                return null;

            return new Plan(type, retypes, removals);
        }
    }

    private static bool Names(SyntaxNode root, string className) => CSharpFileIndex.Of(root).HasIdentifier(className);

    /// <summary>
    /// Whether the class or its interface is named in code a preprocessor directive leaves out, which the compiler
    /// cannot check. The text is searched as it stands, because a name inside an interpolated string is no token of its
    /// own there.
    /// </summary>
    private static bool NamesInDisabledCode(SyntaxNode root, ServiceType type)
    {
        var index = CSharpFileIndex.Of(root);
        if (!index.HasDisabledText)
            return false;
        foreach (var text in index.UnescapedDisabledTexts)
        {
            if (
                text.Contains(type.ClassName, StringComparison.Ordinal)
                || text.Contains(type.InterfaceName, StringComparison.Ordinal)
            )
                return true;
        }
        return false;
    }

    // The class, or one of its constructors, which is what the name in a `new` expression binds to.
    private static bool Refers(ISymbol? symbol, INamedTypeSymbol service) =>
        SymbolEqualityComparer.Default.Equals(symbol, service)
        || symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
            && SymbolEqualityComparer.Default.Equals(constructor.ContainingType, service);

    // The whole name the identifier ends, such as `global::Altinn.App.Core.Internal.Pdf.PdfService`.
    private static TypeSyntax OutermostName(SimpleNameSyntax name)
    {
        TypeSyntax current = name;
        while (
            current.Parent is QualifiedNameSyntax qualified && qualified.Right == current
            || current.Parent is AliasQualifiedNameSyntax alias && alias.Name == current
        )
            current = (TypeSyntax)current.Parent;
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
    private static bool IsParameterOfAnOverload(TypeSyntax node, SemanticModel semantics, CancellationToken token)
    {
        TypeSyntax declared = node.Parent is NullableTypeSyntax nullable ? nullable : node;
        return declared.Parent is ParameterSyntax parameter
            && semantics.GetDeclaredSymbol(parameter, token)?.ContainingSymbol
                is IMethodSymbol { MethodKind: not (MethodKind.LocalFunction or MethodKind.AnonymousFunction) } method
            && method.ContainingType.GetMembers(method.Name).Count(member => !member.IsImplicitlyDeclared) > 1;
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

    /// <summary>The dependency injection call the type is a type argument of, if it is one.</summary>
    private static ServiceCall? ServiceCallOf(TypeSyntax node, SemanticModel semantics, CancellationToken token)
    {
        if (
            node.Parent is not TypeArgumentListSyntax { Parent: GenericNameSyntax generic } arguments
            || InvocationOf(generic) is not { } invocation
            || semantics.GetSymbolInfo(invocation, token).Symbol is not IMethodSymbol method
            || !IsDependencyInjection(method)
        )
            return null;
        return new ServiceCall(generic.Identifier.ValueText, arguments, invocation);
    }

    private static bool IsDependencyInjection(IMethodSymbol method) =>
        _dependencyInjection.Contains((method.ReducedFrom ?? method).ContainingType.ToDisplayString());

    private static bool IsResolvedService(ServiceCall? call) =>
        call is { TypeArguments.Arguments.Count: 1 } && _resolutions.Contains(call.Method);

    /// <summary>
    /// The statement to remove, if the call registers only what the libraries register and nothing else rides on it.
    /// </summary>
    private static ExpressionStatementSyntax? RemovableRegistration(
        ServiceCall? call,
        TypeSyntax service,
        ServiceType type,
        SemanticModel semantics,
        INamedTypeSymbol contract,
        CancellationToken token
    ) =>
        call is not null
        && _registrations.TryGetValue(call.Method, out var lifetime)
        && lifetime == type.Lifetime
        && call.Invocation.ArgumentList.Arguments.Count == 0
        && call.Invocation.Parent
            is ExpressionStatementSyntax { Parent: BlockSyntax or GlobalStatementSyntax } statement
        && IsCalledOnTheLibrariesCollection(call.Invocation, semantics, token)
        && RegistersOnlyTheService(call, service, semantics, contract, token)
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
        SemanticModel semantics,
        CancellationToken token
    ) =>
        invocation.Expression is MemberAccessExpressionSyntax { Expression: var collection }
        && !collection.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any()
        && semantics.GetSymbolInfo(collection, token).Symbol is IParameterSymbol or IPropertySymbol;

    /// <summary>
    /// Whether the registration is the class by itself or the class for its own interface, which is what the
    /// libraries register. A typed HTTP client registered by itself is neither: it is named after the class, where
    /// the libraries name theirs after the interface, so settings the app gives the class's name would stop applying.
    /// </summary>
    private static bool RegistersOnlyTheService(
        ServiceCall call,
        TypeSyntax service,
        SemanticModel semantics,
        INamedTypeSymbol contract,
        CancellationToken token
    )
    {
        var arguments = call.TypeArguments.Arguments;
        return arguments.Count switch
        {
            1 => call.Method != "AddHttpClient",
            2 => arguments[1] == service
                && SymbolEqualityComparer.Default.Equals(semantics.GetSymbolInfo(arguments[0], token).Symbol, contract),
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
    private static bool ProvidesContract(
        SyntaxNode root,
        SemanticModel semantics,
        INamedTypeSymbol contract,
        HashSet<ExpressionStatementSyntax> removedStatements,
        CancellationToken token
    )
    {
        foreach (var declaration in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            if (
                declaration.BaseList is not null
                && semantics.GetDeclaredSymbol(declaration, token) is { } declared
                && declared.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default)
            )
                return true;
        }

        if (!CSharpFileIndex.Of(root).HasIdentifier(contract.Name))
            return false;

        foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            if (
                name.Identifier.ValueText != contract.Name
                || !SymbolEqualityComparer.Default.Equals(semantics.GetSymbolInfo(name, token).Symbol, contract)
            )
                continue;

            var node = OutermostName(name);
            if (
                node.Parent
                is TypeOfExpressionSyntax
                    or UsingDirectiveSyntax { Alias: not null }
                    or TypeArgumentListSyntax { Parent: GenericNameSyntax { Identifier.ValueText: "IEnumerable" } }
            )
                return true;

            if (
                node.Parent is TypeArgumentListSyntax { Parent: GenericNameSyntax generic }
                && InvocationOf(generic) is { } invocation
                && !_resolutions.Contains(generic.Identifier.ValueText)
                && !(invocation.Parent is ExpressionStatementSyntax statement && removedStatements.Contains(statement))
            )
                return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the code gives the class another HTTP client when the app registers the class itself than when the
    /// libraries do. The app's registration gives it the client in the container, which is the one without a name
    /// unless the app registers its own. The libraries' gives it the client named after the interface. They differ
    /// when the app registers an HTTP client, or gives either of the two names settings.
    /// </summary>
    private static bool SetsUpTheHttpClient(
        SyntaxNode root,
        SemanticModel semantics,
        string interfaceName,
        CancellationToken token
    )
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case IdentifierNameSyntax { Identifier.ValueText: "HttpClientFactoryOptions" }:
                case TypeOfExpressionSyntax typeOf when IsHttpClient(semantics.GetTypeInfo(typeOf.Type, token).Type):
                case InvocationExpressionSyntax invocation
                    when semantics.GetSymbolInfo(invocation, token).Symbol is IMethodSymbol method
                        && (
                            method.TypeArguments.Any(IsHttpClient) && !_resolutions.Contains(method.Name)
                            || method.Name == "AddHttpClient"
                                && MayNameTheClient(semantics, invocation, interfaceName, token)
                        ):
                    return true;
            }
        }

        return false;
    }

    private static bool IsHttpClient(ITypeSymbol? type) =>
        type is { Name: "HttpClient" } && type.ContainingNamespace?.ToDisplayString() == "System.Net.Http";

    /// <summary>
    /// Whether the call takes a client name that can be one of the two the class gets: the empty name, the interface's
    /// name, or a name that is not a constant.
    /// </summary>
    private static bool MayNameTheClient(
        SemanticModel semantics,
        InvocationExpressionSyntax invocation,
        string interfaceName,
        CancellationToken token
    ) =>
        semantics.GetOperation(invocation, token) is IInvocationOperation operation
        && operation.Arguments.Any(argument =>
            argument.Parameter is { Name: "name", Type.SpecialType: SpecialType.System_String }
            && (
                argument.Value.ConstantValue is not { HasValue: true, Value: string { Length: > 0 } name }
                || name == interfaceName
            )
        );

    /// <summary>Whether every value of the class in the code is used in a way the interface allows.</summary>
    private static bool UsesOnlyContract(
        SyntaxNode root,
        SemanticModel semantics,
        INamedTypeSymbol service,
        INamedTypeSymbol contract,
        CancellationToken token
    )
    {
        foreach (var node in root.DescendantNodes(ShouldDescendForContractUse))
        {
            if (node is not ExpressionSyntax expression || CanSkipContractCheck(expression))
                continue;
            if (
                !SymbolEqualityComparer.Default.Equals(semantics.GetTypeInfo(expression, token).Type, service)
                || semantics.GetSymbolInfo(expression, token).Symbol is ITypeSymbol
            )
                continue;

            if (!IsContractUse(expression, semantics, service, contract, token))
                return false;
        }

        return true;
    }

    private static bool ShouldDescendForContractUse(SyntaxNode node) =>
        node
            is not (
                UsingDirectiveSyntax
                or AttributeListSyntax
                or BaseListSyntax
                or TypeParameterListSyntax
                or TypeParameterConstraintClauseSyntax
            )
        && !IsPureTypeSlot(node);

    private static bool IsPureTypeSlot(SyntaxNode node) =>
        node.Parent switch
        {
            BaseNamespaceDeclarationSyntax ns => ns.Name == node,
            TypeArgumentListSyntax => true,
            VariableDeclarationSyntax declaration => declaration.Type == node && node is not ArrayTypeSyntax,
            ParameterSyntax parameter => parameter.Type == node && node is not ArrayTypeSyntax,
            PropertyDeclarationSyntax property => property.Type == node && node is not ArrayTypeSyntax,
            EventDeclarationSyntax evt => evt.Type == node && node is not ArrayTypeSyntax,
            IndexerDeclarationSyntax indexer => indexer.Type == node && node is not ArrayTypeSyntax,
            MethodDeclarationSyntax method => method.ReturnType == node && node is not ArrayTypeSyntax,
            DelegateDeclarationSyntax del => del.ReturnType == node && node is not ArrayTypeSyntax,
            LocalFunctionStatementSyntax local => local.ReturnType == node && node is not ArrayTypeSyntax,
            ObjectCreationExpressionSyntax creation => creation.Type == node && node is not ArrayTypeSyntax,
            CastExpressionSyntax cast => cast.Type == node && node is not ArrayTypeSyntax,
            TypeOfExpressionSyntax typeOf => typeOf.Type == node && node is not ArrayTypeSyntax,
            DefaultExpressionSyntax def => def.Type == node && node is not ArrayTypeSyntax,
            _ => false,
        };

    private static bool CanSkipContractCheck(ExpressionSyntax expression)
    {
        if (
            expression
                is PredefinedTypeSyntax
                    or QualifiedNameSyntax
                    or AliasQualifiedNameSyntax
                    or NullableTypeSyntax
                    or ArrayTypeSyntax
                    or PointerTypeSyntax
                    or RefTypeSyntax
                    or FunctionPointerTypeSyntax
                    or TupleTypeSyntax
                    or InterpolatedStringExpressionSyntax
                    or TypeOfExpressionSyntax
                    or SizeOfExpressionSyntax
                    or ThisExpressionSyntax
                    or BaseExpressionSyntax
                    or AnonymousFunctionExpressionSyntax
                    or ArrayCreationExpressionSyntax
                    or ImplicitArrayCreationExpressionSyntax
                    or CollectionExpressionSyntax
            || (expression is LiteralExpressionSyntax literal && !literal.IsKind(SyntaxKind.DefaultLiteralExpression))
            || IsPureTypeSlot(expression)
        )
            return true;

        return expression.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == expression => true,
            ParenthesizedExpressionSyntax => true,
            ExpressionStatementSyntax => true,
            PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } => true,
            BinaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.CoalesceExpression
                    or (int)SyntaxKind.EqualsExpression
                    or (int)SyntaxKind.NotEqualsExpression,
            } => true,
            IsPatternExpressionSyntax
            {
                Pattern: ConstantPatternSyntax or UnaryPatternSyntax { Pattern: ConstantPatternSyntax },
            } => true,
            ConditionalExpressionSyntax conditional when conditional.Condition != expression => true,
            _ => false,
        };
    }

    private static bool IsContractUse(
        ExpressionSyntax expression,
        SemanticModel semantics,
        INamedTypeSymbol service,
        INamedTypeSymbol contract,
        CancellationToken token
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
                        semantics.GetSymbolInfo(access, token).Symbol,
                        semantics.Compilation,
                        service,
                        contract
                    );
            case AssignmentExpressionSyntax assignment
                when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    || assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression):
                return assignment.Left == expression
                    || ConvertsAsContract(expression, semantics, service, contract, token);
            case EqualsValueClauseSyntax:
            case ReturnStatementSyntax:
            case ArrowExpressionClauseSyntax:
                return ConvertsAsContract(expression, semantics, service, contract, token);
            case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                when semantics.GetOperation(call, token) is INameOfOperation:
                return true;
            case ArgumentSyntax argument:
                return semantics.GetOperation(argument, token) is IArgumentOperation { Parameter: { } parameter }
                    && AcceptsContract(parameter, semantics.Compilation, service, contract);
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether the value ends up where the interface fits: somewhere typed with the class, which is replaced with every
    /// other reference, or with a type the interface converts to.
    /// </summary>
    private static bool ConvertsAsContract(
        ExpressionSyntax expression,
        SemanticModel semantics,
        INamedTypeSymbol service,
        INamedTypeSymbol contract,
        CancellationToken token
    ) =>
        semantics.GetTypeInfo(expression, token).ConvertedType is { } target
        && target.TypeKind != TypeKind.TypeParameter
        && (
            SymbolEqualityComparer.Default.Equals(target, service)
            || semantics.Compilation.ClassifyConversion(contract, target).IsImplicit
        );

    /// <summary>
    /// Whether the parameter takes the interface as it took the class. A type parameter does not: it would be inferred
    /// as the interface where it was the class, which can change what the call does.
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
            return false;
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
            return false;
        if (member is IMethodSymbol { ReducedFrom: { } extension })
            return AcceptsContract(extension.Parameters[0], compilation, service, contract);

        var definition = member.OriginalDefinition;
        if (definition.ContainingType?.SpecialType == SpecialType.System_Object)
            return true;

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
    /// Whether a call written for the class's method means the same for the interface's: the same parameter names, for
    /// named arguments, and the same defaults, for the arguments a call leaves out.
    /// </summary>
    private static bool IsCalledTheSameWay(ISymbol declared, ISymbol implementation)
    {
        if (declared is not IMethodSymbol contractMethod || implementation is not IMethodSymbol serviceMethod)
            return true;
        return contractMethod.Parameters.Length == serviceMethod.Parameters.Length
            && contractMethod
                .Parameters.Zip(serviceMethod.Parameters)
                .All(pair =>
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
