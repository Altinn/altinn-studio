using System.Collections.Concurrent;
using Altinn.App.Analyzers.Process;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.App.Analyzers;

/// <summary>
/// Reports app code that reads the user from the HTTP context, such as <c>HttpContext.User</c> or
/// <c>UserHelper.GetUserContext</c>. In callback code, which v9 runs in a workflow-engine callback whose HTTP context
/// holds no user, the read is an error, and so is a test for a caller other than <c>Authenticated.App</c>, such as
/// <c>Authenticated.User</c>, in a member that does not also test for <c>Authenticated.App</c>. Elsewhere the read is
/// a warning, except in the request pipeline, such as
/// controllers and middleware, where the HTTP context holds the request's user.
/// </summary>
/// <remarks>
/// Callback code is the members of a type that are <see cref="CallbackEntryPoints"/>, and the members of the same type
/// they call or reference, transitively, with the lambdas and local functions inside them. Calls into other types,
/// base classes included, are not followed.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CallbackUserAnalyzer : DiagnosticAnalyzer
{
    private static readonly SymbolEqualityComparer _comparer = SymbolEqualityComparer.Default;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [
            Diagnostics.Authorization.CallbackReadsHttpContextUser,
            Diagnostics.Authorization.CallbackExpectsOtherCaller,
            Diagnostics.Authorization.ReadsHttpContextUser,
        ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startContext =>
        {
            if (!startContext.Options.AnalyzerConfigOptionsProvider.IsAltinnApp())
                return;

            var compilation = startContext.Compilation;
            var reads = UserReads.Create(compilation);
            var callers = Callers.Create(compilation);
            var entryPoints = CallbackEntryPoints.Create(compilation);
            var pipeline = RequestPipeline.Create(compilation);

            startContext.RegisterSymbolStartAction(
                symbolContext => AnalyzeType(symbolContext, reads, callers, entryPoints, pipeline),
                SymbolKind.NamedType
            );
        });
    }

    private static void AnalyzeType(
        SymbolStartAnalysisContext context,
        UserReads reads,
        Callers callers,
        CallbackEntryPoints entryPoints,
        RequestPipeline pipeline
    )
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var analysis = new TypeAnalysis(
            type,
            entryPoints.Find(type),
            entryPoints.Implemented(type),
            pipeline.Contains(type),
            reads,
            callers
        );
        context.RegisterOperationAction(
            analysis.Record,
            OperationKind.Invocation,
            OperationKind.PropertyReference,
            OperationKind.MethodReference,
            OperationKind.Conversion,
            OperationKind.IsType,
            OperationKind.DeclarationPattern,
            OperationKind.TypePattern,
            OperationKind.RecursivePattern
        );
        context.RegisterSymbolEndAction(analysis.Report);
    }

    /// <summary>
    /// The member that code belongs to, as declared: an operation's containing symbol is the member a lambda or local
    /// function is written in, and a partial method is named by its declaring part.
    /// </summary>
    private static ISymbol Member(ISymbol symbol)
    {
        if (symbol is IMethodSymbol method)
            return method.PartialDefinitionPart ?? method.OriginalDefinition;

        return symbol.OriginalDefinition;
    }

    // Calls are followed only to members of the type itself: not to base classes, nested types or other types.
    private static bool IsIn(ISymbol member, INamedTypeSymbol type) =>
        _comparer.Equals(member.ContainingType?.OriginalDefinition, type);

    private static string Name(ISymbol member)
    {
        if (member.ContainingType is null)
            return member.Name;

        var type = member.ContainingType.Name;
        if (member is IMethodSymbol method)
        {
            if (method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor)
                return $"{type}.{type}";
            if (method.AssociatedSymbol is { } property)
                return $"{type}.{SimpleName(property)}";
        }

        return $"{type}.{SimpleName(member)}";
    }

    // An explicit interface implementation is named after the interface member.
    private static string SimpleName(ISymbol member) => member.Name.Substring(member.Name.LastIndexOf('.') + 1);

    // nameof(HttpContext.User) neither reads nor calls anything, and cannot test the caller.
    private static bool IsInNameOf(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is INameOfOperation)
                return true;
        }

        return false;
    }

    // Assigned, as P = x, or a target of a deconstruction, as (P, y) = (x, z), and not read.
    private static bool IsWritten(IOperation operation)
    {
        var target = operation;
        while (target.Parent is ITupleOperation tuple)
        {
            target = tuple;
        }

        return target.Parent is ISimpleAssignmentOperation or IDeconstructionAssignmentOperation
            && ReferenceEquals(((IAssignmentOperation)target.Parent).Target, target);
    }

    /// <summary>
    /// The code of one type: what it reads, what it tests the caller for, and which members of the type it calls. At
    /// the end of the type, the members reachable from its entry points are callback code.
    /// </summary>
    private sealed class TypeAnalysis(
        INamedTypeSymbol type,
        List<(IMethodSymbol Method, string EntryPoint)> entryPoints,
        string? implemented,
        bool inPipeline,
        UserReads reads,
        Callers callers
    )
    {
        // Node is the code an operation is in, for reachability: its member, or a lambda or local function in a
        // constructor or initializer.
        private readonly ConcurrentBag<(ISymbol Node, ISymbol Member, Location Location, UserRead Read)> _reads = [];
        private readonly ConcurrentBag<(
            ISymbol Node,
            ISymbol Member,
            Location Location,
            string Description
        )> _callerTests = [];
        private readonly ConcurrentDictionary<ISymbol, bool> _testsForApp = new(_comparer);
        private readonly ConcurrentBag<(ISymbol From, ISymbol To)> _calls = [];

        internal void Record(OperationAnalysisContext context)
        {
            var operation = context.Operation;
            if (IsInNameOf(operation))
                return;

            var member = Member(context.ContainingSymbol);

            // A lambda or local function in a constructor or initializer runs when it is called, not while the type
            // is built, so it is code of its own, reached only when the constructor calls it. A method group handed out
            // there is not followed.
            var node = member;
            if (IsConstruction(member) && Function(operation) is { } function)
                node = function;

            if (reads.Describe(operation) is { } read)
                _reads.Add((node, member, operation.Syntax.GetLocation(), read));

            var deferred = IsConstruction(node) && operation is IMethodReferenceOperation;
            if (!deferred)
            {
                foreach (var callee in Callees(operation))
                {
                    if (IsIn(callee, type))
                        _calls.Add((node, callee));
                }
            }

            // The exemption for testing for Authenticated.App too is per member, whichever code in it runs when.
            if (callers.TestForOtherCaller(operation) is { } description)
                _callerTests.Add((node, member, operation.Syntax.GetLocation(), description));
            else if (callers.TestsForApp(operation))
                _testsForApp.TryAdd(member, true);
        }

        // The outermost lambda or local function the operation is in, within its member.
        private static ISymbol? Function(IOperation operation)
        {
            ISymbol? function = null;
            for (var current = operation.Parent; current is not null; current = current.Parent)
            {
                function = current switch
                {
                    IAnonymousFunctionOperation lambda => lambda.Symbol,
                    ILocalFunctionOperation local => local.Symbol.OriginalDefinition,
                    _ => function,
                };
            }

            return function;
        }

        internal void Report(SymbolAnalysisContext context)
        {
            var callbackCode = CallbackCode();

            foreach (var (node, member, location, read) in _reads)
            {
                if (callbackCode.TryGetValue(node, out var entryPoint))
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            Diagnostics.Authorization.CallbackReadsHttpContextUser,
                            location,
                            Name(member),
                            read.Description,
                            entryPoint
                        )
                    );
                }
                else if (!inPipeline && !read.Obsolete)
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            Diagnostics.Authorization.ReadsHttpContextUser,
                            location,
                            Name(member),
                            read.Description
                        )
                    );
                }
            }

            foreach (var (node, member, location, description) in _callerTests)
            {
                // Testing for Authenticated.App too is the shape that works in a request and in a callback.
                if (callbackCode.TryGetValue(node, out var entryPoint) && !_testsForApp.ContainsKey(member))
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            Diagnostics.Authorization.CallbackExpectsOtherCaller,
                            location,
                            Name(member),
                            description,
                            entryPoint
                        )
                    );
                }
            }
        }

        /// <summary>
        /// The members reachable from the entry points, each with the entry point it runs for. A member reached from
        /// several entry points gets the first one declared. The instance constructors and initializers count as
        /// entry points for the first one: the app builds the type in the callback to run it.
        /// </summary>
        private Dictionary<ISymbol, string> CallbackCode()
        {
            if (entryPoints.Count == 0 && implemented is null)
                return new Dictionary<ISymbol, string>(_comparer);

            var calls = _calls.ToLookup(call => call.From, call => call.To, _comparer);
            var ordered = entryPoints
                .Select(entry => (Member: Member(entry.Method), entry.EntryPoint))
                .OrderBy(entry => entry.Member.Locations.FirstOrDefault()?.SourceTree?.FilePath, StringComparer.Ordinal)
                .ThenBy(entry => entry.Member.Locations.FirstOrDefault()?.SourceSpan.Start)
                .ToList();
            // A type that inherits every callback member it has is still built in the callback.
            var first = ordered.Count > 0 ? ordered[0].EntryPoint : implemented ?? "";
            ordered.AddRange(type.GetMembers().Where(IsConstruction).Select(member => (member, first)));

            var callbackCode = new Dictionary<ISymbol, string>(_comparer);
            foreach (var (member, entryPoint) in ordered)
            {
                if (!callbackCode.ContainsKey(member))
                    callbackCode[member] = entryPoint;
            }

            foreach (var (member, entryPoint) in ordered)
            {
                var pending = new Stack<ISymbol>([member]);
                while (pending.Count > 0)
                {
                    foreach (var callee in calls[pending.Pop()])
                    {
                        if (callbackCode.ContainsKey(callee))
                            continue;
                        callbackCode[callee] = entryPoint;
                        pending.Push(callee);
                    }
                }
            }

            return callbackCode;
        }

        // An instance constructor, or the field or property whose initializer the code is in.
        private bool IsConstruction(ISymbol member) =>
            !member.IsStatic
            && IsIn(member, type)
            && member is IMethodSymbol { MethodKind: MethodKind.Constructor } or IFieldSymbol or IPropertySymbol;

        // The members that an invocation, method group or property reference runs.
        private static IEnumerable<ISymbol> Callees(IOperation operation)
        {
            IEnumerable<IMethodSymbol?> methods = operation switch
            {
                IInvocationOperation invocation => [invocation.TargetMethod],
                IMethodReferenceOperation reference => [reference.Method],
                IPropertyReferenceOperation reference => Accessors(reference),
                _ => [],
            };

            foreach (var method in methods)
            {
                if (method is null || method.MethodKind is MethodKind.AnonymousFunction)
                    continue;

                // A local function is part of the member it is in, except in a constructor or initializer, where it
                // is code of its own that runs when called.
                if (method.MethodKind is MethodKind.LocalFunction)
                {
                    if (operation is IInvocationOperation)
                        yield return method.OriginalDefinition;
                    continue;
                }

                yield return Member(method.ReducedFrom ?? method);
            }
        }

        // A property's getter when it is read, its setter when it is assigned, and both when it is read and written,
        // as in P += x, P++ and P ??= x.
        private static IEnumerable<IMethodSymbol?> Accessors(IPropertyReferenceOperation reference)
        {
            var parent = reference.Parent;
            var assigned = IsWritten(reference);
            var readAndWritten =
                parent is ICompoundAssignmentOperation compound && ReferenceEquals(compound.Target, reference)
                || parent is ICoalesceAssignmentOperation coalesce && ReferenceEquals(coalesce.Target, reference)
                || parent is IIncrementOrDecrementOperation increment && ReferenceEquals(increment.Target, reference);

            if (!assigned)
                yield return reference.Property.GetMethod;
            if (assigned || readAndWritten)
                yield return reference.Property.SetMethod;
        }
    }

    /// <summary>
    /// Tests and casts of the caller, <c>IAuthenticationContext.Current</c>, to its <c>Authenticated</c> subtypes.
    /// </summary>
    private sealed class Callers(ImmutableArray<INamedTypeSymbol> others, INamedTypeSymbol? app)
    {
        // The callers a workflow-engine callback never has, since Current is always Authenticated.App there. None and
        // Unknown are left out: a test for them guards against a caller that is missing, and never being true is fine.
        private static readonly string[] _otherCallers = ["User", "Org", "ServiceOwner", "SystemUser"];

        internal static Callers Create(Compilation compilation) =>
            new(
                [
                    .. _otherCallers
                        .Select(name =>
                            compilation.GetTypeByMetadataName($"Altinn.App.Core.Features.Auth.Authenticated+{name}")
                        )
                        .OfType<INamedTypeSymbol>(),
                ],
                compilation.GetTypeByMetadataName("Altinn.App.Core.Features.Auth.Authenticated+App")
            );

        /// <summary>
        /// What the operation does, such as "casts the caller to Authenticated.User", if it is a cast or type test
        /// for a caller other than the app, of a value that is not already one.
        /// </summary>
        internal string? TestForOtherCaller(IOperation operation)
        {
            if (Test(operation) is not { } test || test.Target is not INamedTypeSymbol target)
                return null;
            if (!others.Contains(target, _comparer) || _comparer.Equals(test.Input, target))
                return null;

            var name = $"Authenticated.{target.Name}";
            return test.Cast ? $"casts the caller to {name}" : $"tests whether the caller is {name}";
        }

        internal bool TestsForApp(IOperation operation) =>
            app is not null && Test(operation) is { } test && _comparer.Equals(test.Target, app);

        private static (ITypeSymbol? Target, ITypeSymbol? Input, bool Cast)? Test(IOperation operation) =>
            operation switch
            {
                IConversionOperation conversion when !conversion.IsImplicit => (
                    conversion.Type,
                    conversion.Operand.Type,
                    true
                ),
                IIsTypeOperation isType => (isType.TypeOperand, isType.ValueOperand.Type, false),
                IDeclarationPatternOperation pattern => (pattern.MatchedType, pattern.InputType, false),
                ITypePatternOperation pattern => (pattern.MatchedType, pattern.InputType, false),
                IRecursivePatternOperation pattern => (pattern.MatchedType, pattern.InputType, false),
                _ => null,
            };
    }

    private sealed record UserRead(string Description, bool Obsolete);

    /// <summary>
    /// The APIs that read the user from the HTTP context, matched by symbol.
    /// </summary>
    private sealed class UserReads
    {
        private static readonly (string Type, string Method, string Description)[] _methods =
        [
            (
                "Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions",
                "GetTokenAsync",
                "calls HttpContext.GetTokenAsync"
            ),
            ("Altinn.App.Core.Helpers.UserHelper", "GetUserContext", "calls UserHelper.GetUserContext"),
            ("Altinn.App.Core.Helpers.AuthenticationHelper", "GetUserId", "calls AuthenticationHelper.GetUserId"),
            (
                "Altinn.App.Core.Internal.Auth.IUserTokenProvider",
                "GetUserToken",
                "calls IUserTokenProvider.GetUserToken"
            ),
        ];

        private const string AuthorizationHeader = "Authorization";
        private const string ReadsAuthorizationHeader = "reads the Authorization header";

        // The cookie with the user's token: General.RuntimeCookieName, and the default of AppSettings.RuntimeCookieName.
        private const string RuntimeCookie = "AltinnStudioRuntime";
        private const string ReadsRuntimeCookie = "reads the runtime cookie";

        private readonly IPropertySymbol? _httpContextUser;
        private readonly INamedTypeSymbol? _headerDictionary;
        private readonly IPropertySymbol? _authorization;
        private readonly IFieldSymbol? _authorizationName;
        private readonly INamedTypeSymbol? _cookieCollection;
        private readonly IPropertySymbol? _runtimeCookieName;
        private readonly Dictionary<IMethodSymbol, UserRead> _reads;

        private UserReads(
            IPropertySymbol? httpContextUser,
            INamedTypeSymbol? headerDictionary,
            IFieldSymbol? authorizationName,
            INamedTypeSymbol? cookieCollection,
            IPropertySymbol? runtimeCookieName,
            Dictionary<IMethodSymbol, UserRead> reads
        )
        {
            _cookieCollection = cookieCollection;
            _runtimeCookieName = runtimeCookieName;
            _httpContextUser = httpContextUser;
            _headerDictionary = headerDictionary;
            _authorization = headerDictionary
                ?.GetMembers(AuthorizationHeader)
                .OfType<IPropertySymbol>()
                .FirstOrDefault();
            _authorizationName = authorizationName;
            _reads = reads;
        }

        internal static UserReads Create(Compilation compilation)
        {
            var obsolete = compilation.GetTypeByMetadataName("System.ObsoleteAttribute");
            var reads = new Dictionary<IMethodSymbol, UserRead>(_comparer);
            foreach (var (typeName, methodName, description) in _methods)
            {
                var type = compilation.GetTypeByMetadataName(typeName);
                foreach (var method in type?.GetMembers(methodName).OfType<IMethodSymbol>() ?? [])
                {
                    reads[method] = new UserRead(description, IsObsolete(method, obsolete));
                }
            }

            return new UserReads(
                compilation
                    .GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpContext")
                    ?.GetMembers("User")
                    .OfType<IPropertySymbol>()
                    .FirstOrDefault(),
                compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.IHeaderDictionary"),
                compilation
                    .GetTypeByMetadataName("Microsoft.Net.Http.Headers.HeaderNames")
                    ?.GetMembers(AuthorizationHeader)
                    .OfType<IFieldSymbol>()
                    .FirstOrDefault(),
                compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.IRequestCookieCollection"),
                compilation
                    .GetTypeByMetadataName("Altinn.App.Core.Configuration.AppSettings")
                    ?.GetMembers("RuntimeCookieName")
                    .OfType<IPropertySymbol>()
                    .FirstOrDefault(),
                reads
            );
        }

        // The compiler already warns where an obsolete member is used.
        private static bool IsObsolete(ISymbol symbol, INamedTypeSymbol? obsolete)
        {
            for (ISymbol? current = symbol; current is not null; current = current.ContainingType)
            {
                if (current.GetAttributes().Any(attribute => _comparer.Equals(attribute.AttributeClass, obsolete)))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// What the operation reads, if it reads the user from the HTTP context.
        /// </summary>
        internal UserRead? Describe(IOperation operation)
        {
            switch (operation)
            {
                case IInvocationOperation invocation:
                {
                    var method = invocation.TargetMethod.ReducedFrom ?? invocation.TargetMethod;
                    if (_reads.TryGetValue(method.OriginalDefinition, out var read))
                        return read;

                    if (
                        method.Name == "TryGetValue"
                        && IsHeaderDictionary(invocation.Instance?.Type)
                        // Arguments come in evaluation order, so a named key may not be the first.
                        && invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0) is { } key
                        && IsAuthorizationName(key.Value)
                    )
                        return new UserRead(ReadsAuthorizationHeader, false);

                    if (
                        method.Name == "TryGetValue"
                        && IsCookieCollection(invocation.Instance?.Type)
                        && invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)
                            is { } cookie
                        && IsRuntimeCookieName(cookie.Value)
                    )
                        return new UserRead(ReadsRuntimeCookie, false);

                    return null;
                }
                case IPropertyReferenceOperation reference when !IsWritten(reference):
                {
                    if (IsHttpContextUser(reference.Property))
                        return new UserRead("reads HttpContext.User", false);

                    var instanceType = reference.Instance?.Type;
                    if (
                        reference.Property.IsIndexer
                        && IsCookieCollection(instanceType)
                        && reference.Arguments.Length > 0
                        && IsRuntimeCookieName(reference.Arguments[0].Value)
                    )
                        return new UserRead(ReadsRuntimeCookie, false);

                    if (!IsHeaderDictionary(instanceType))
                        return null;

                    var isAuthorization = reference.Property.IsIndexer
                        ? reference.Arguments.Length > 0 && IsAuthorizationName(reference.Arguments[0].Value)
                        : IsAuthorizationProperty(reference.Property, instanceType);
                    return isAuthorization ? new UserRead(ReadsAuthorizationHeader, false) : null;
                }
                default:
                    return null;
            }
        }

        private bool IsHttpContextUser(IPropertySymbol property)
        {
            if (_httpContextUser is null)
                return false;

            for (var current = property; current is not null; current = current.OverriddenProperty)
            {
                if (_comparer.Equals(current.OriginalDefinition, _httpContextUser))
                    return true;
            }

            return false;
        }

        private bool IsHeaderDictionary(ITypeSymbol? type) =>
            _headerDictionary is not null
            && type is not null
            && (_comparer.Equals(type, _headerDictionary) || type.AllInterfaces.Contains(_headerDictionary, _comparer));

        private bool IsCookieCollection(ITypeSymbol? type) =>
            _cookieCollection is not null
            && type is not null
            && (_comparer.Equals(type, _cookieCollection) || type.AllInterfaces.Contains(_cookieCollection, _comparer));

        // The name of the runtime cookie as a constant, such as General.RuntimeCookieName, or AppSettings.RuntimeCookieName.
        private bool IsRuntimeCookieName(IOperation value)
        {
            while (value is IConversionOperation { IsImplicit: true } conversion)
            {
                value = conversion.Operand;
            }

            if (value.ConstantValue is { HasValue: true, Value: string name })
                return string.Equals(name, RuntimeCookie, StringComparison.OrdinalIgnoreCase);

            return value is IPropertyReferenceOperation property
                && _runtimeCookieName is not null
                && _comparer.Equals(property.Property.OriginalDefinition, _runtimeCookieName);
        }

        private bool IsAuthorizationProperty(IPropertySymbol property, ITypeSymbol? instanceType) =>
            _authorization is not null
            && (
                _comparer.Equals(property.OriginalDefinition, _authorization)
                || _comparer.Equals(instanceType?.FindImplementationForInterfaceMember(_authorization), property)
            );

        // A constant such as "authorization", or HeaderNames.Authorization, which is a static readonly field.
        private bool IsAuthorizationName(IOperation value)
        {
            while (value is IConversionOperation { IsImplicit: true } conversion)
            {
                value = conversion.Operand;
            }

            if (value.ConstantValue is { HasValue: true, Value: string name })
                return string.Equals(name, AuthorizationHeader, StringComparison.OrdinalIgnoreCase);

            return value is IFieldReferenceOperation field
                && _authorizationName is not null
                && _comparer.Equals(field.Field, _authorizationName);
        }
    }

    /// <summary>
    /// Code in the request pipeline, where the HTTP context holds the request's user: controllers, MVC and endpoint
    /// filters, middleware and the top-level statements in Program.cs.
    /// </summary>
    private sealed class RequestPipeline(
        INamedTypeSymbol? controllerBase,
        ImmutableArray<INamedTypeSymbol> interfaces,
        INamedTypeSymbol? httpContext
    )
    {
        internal static RequestPipeline Create(Compilation compilation) =>
            new(
                compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase"),
                [
                    .. new[]
                    {
                        "Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata",
                        "Microsoft.AspNetCore.Http.IMiddleware",
                        "Microsoft.AspNetCore.Http.IEndpointFilter",
                    }
                        .Select(compilation.GetTypeByMetadataName)
                        .OfType<INamedTypeSymbol>(),
                ],
                compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpContext")
            );

        internal bool Contains(INamedTypeSymbol type)
        {
            for (
                var current = type.BaseType;
                current is not null && controllerBase is not null;
                current = current.BaseType
            )
            {
                if (_comparer.Equals(current.OriginalDefinition, controllerBase))
                    return true;
            }

            if (type.AllInterfaces.Any(@interface => interfaces.Contains(@interface.OriginalDefinition, _comparer)))
                return true;

            if (!type.GetMembers(WellKnownMemberNames.TopLevelStatementsEntryPointMethodName).IsEmpty)
                return true;

            // Convention middleware, which the framework calls with the request's HttpContext.
            return httpContext is not null
                && type.GetMembers()
                    .OfType<IMethodSymbol>()
                    .Any(method =>
                        method.Name is "Invoke" or "InvokeAsync"
                        && method.DeclaredAccessibility == Accessibility.Public
                        && method.Parameters.Length > 0
                        && _comparer.Equals(method.Parameters[0].Type, httpContext)
                    );
        }
    }
}
