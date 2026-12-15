using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;

/// <summary>
/// Reads the user id from <c>IAuthenticationContext</c> instead of the HTTP context in code that v9 runs only in a
/// workflow engine callback, whose HTTP context holds no user, such as an <c>IInstantiationProcessor</c>: v9 runs
/// <c>DataCreation</c> at task start, so a v8 prefill of the submitter that reads the user id there finds none.
/// </summary>
/// <remarks>
/// <para>
/// The match is a read of the user id through <c>accessor.HttpContext</c>, whose value is used, in an instance method,
/// property or indexer of a class that implements <c>IInstantiationProcessor</c>, <c>ISigneeProvider</c>,
/// <c>IEFormidlingMetadata</c>, <c>IEFormidlingReceivers</c> or <c>IFiksArkivPayloadGenerator</c>. The read is
/// <c>accessor.HttpContext.User.GetUserIdAsInt()</c>, <c>AuthenticationHelper.GetUserId(accessor.HttpContext)</c>, or
/// the user id claim's value, <c>accessor.HttpContext.User.FindFirst(type)?.Value</c> or
/// <c>accessor.HttpContext.User.FindFirstValue(type)</c>, where the type is the constant <c>"urn:altinn:userid"</c>,
/// such as <c>AltinnCoreClaimTypes.UserId</c>. Any member access between the accessor and the call may be conditional
/// or null-forgiving. The accessor is an <c>IHttpContextAccessor</c> field, auto-property or primary constructor
/// parameter of the class, the same one for every read in it. The read becomes a switch on
/// <c>IAuthenticationContext.Current</c>: the user's id in a user's request, the id of the user an
/// <c>Authenticated.App</c> acts for in a callback, and <c>null</c> otherwise. In place of <c>GetUserId</c> it falls
/// back to 0, and in place of the claim it gives the id's digits, so each read keeps its type.
/// </para>
/// <para>
/// The switch uses the class's own <c>IAuthenticationContext</c>, as an app on 8.6 or later may have, when it is set
/// once the class is constructed: a primary constructor parameter, or a field or property that the constructor assigns
/// a parameter to, or that its declaration initializes with something other than <c>null</c>. Otherwise it adds one
/// next to the accessor: a parameter after it in the primary constructor, or in the one constructor that assigns it, as
/// <c>_accessor = accessor</c> or <c>this._accessor = accessor</c>, with a <c>private readonly</c> field and its
/// assignment. When nothing else uses the accessor afterwards, it is removed, or replaced where the new one is added.
/// The constructor changes only when the app neither constructs the class, with <c>new</c> or through
/// <c>ActivatorUtilities</c>, nor derives from it.
/// </para>
/// <para>
/// Left alone, without a message: a class that implements none of these, such as a gateway or a payment processor,
/// whose code v9 also runs in a user's request, where the switch could only lose an enterprise user's id; a class with
/// more than one constructor or part, a constructor with an optional parameter, code excluded by a preprocessor
/// condition, reads through more than one accessor, an accessor field declared together with another or assigned
/// through an expression other than <c>this</c>, or no place for the new parameter; reads in a constructor, an
/// initializer, a static member, an expression tree or a query expression's clauses, through an accessor that is not a
/// member of the class, or whose value is discarded; and every other read of the user, such as
/// <c>UserHelper.GetUserContext</c>, <c>GetPartyIdAsInt</c>, another claim, the user id claim itself or its value
/// without <c>?.</c>, <c>Claims</c>, the Authorization header or an <c>is Authenticated.User</c> test. The v9 build
/// reports them.
/// </para>
/// <para>
/// The switch works anywhere in the class: in a user's request it gives the id the v8 read gave, except for an
/// enterprise user, who is an <c>Authenticated.Org</c> in v9 and gets <c>null</c>. In v9,
/// <c>IProfileClient.GetUserProfile</c> uses the service owner's token in a callback, so the profile lookup that usually
/// follows keeps working. <c>Authenticated.App</c> and <c>InitiatingClient</c> are new in v9, and
/// <c>IAuthenticationContext</c> in 8.6, so they are named in full until the upgrade finalizes the names, as is
/// <c>CultureInfo</c>, which the file may have no using for.
/// </para>
/// <para>
/// Each rewrite is reported at the line of the read in the file before the rewrite, with the interface the class's
/// code runs for. The first in a class also says how the constructor changed, for code that constructs the class,
/// such as a test.
/// </para>
/// <para>
/// Seen in the survey of the apps deployed on 2026-12-09 for issue #22435: 52 apps in production and 67 in tt02, all
/// on v8, read the user from the HTTP context in code v9 runs as a callback, most of them to prefill the submitter from
/// the user's profile in <c>DataCreation</c> with <c>GetUserIdAsInt</c>. The other interfaces and reads were added in
/// review, not seen in the survey.
/// </para>
/// </remarks>
internal sealed class UserIdFromHttpContextInCallbackCodeScenario : IKnownScenario
{
    private const string ClaimsPrincipalExtensionsName = "Altinn.App.Core.Extensions.ClaimsPrincipalExtensions";
    private const string AuthenticationHelperName = "Altinn.App.Core.Helpers.AuthenticationHelper";
    private const string ClaimsPrincipalName = "System.Security.Claims.ClaimsPrincipal";
    private const string PrincipalExtensionsName = "System.Security.Claims.PrincipalExtensions";
    private const string ClaimName = "System.Security.Claims.Claim";
    private const string AccessorTypeName = "Microsoft.AspNetCore.Http.IHttpContextAccessor";
    private const string HttpContextTypeName = "Microsoft.AspNetCore.Http.HttpContext";
    private const string ExpressionTypeName = "System.Linq.Expressions.Expression";
    private const string ActivatorUtilitiesName = "Microsoft.Extensions.DependencyInjection.ActivatorUtilities";
    private const string AuthenticationContextName = "Altinn.App.Core.Features.Auth.IAuthenticationContext";
    private const string AuthenticatedName = "Altinn.App.Core.Features.Auth.Authenticated";
    private const string InitiatingClientName = "Altinn.App.Core.Features.Auth.InitiatingClient";
    private const string CultureInfoName = "System.Globalization.CultureInfo";
    private const string FieldName = "_authenticationContext";
    private const string ParameterName = "authenticationContext";

    /// <summary>
    /// The type of the user id claim: the value of the constant <c>AltinnCoreClaimTypes.UserId</c>.
    /// </summary>
    private const string UserIdClaimType = "urn:altinn:userid";

    /// <summary>
    /// The v8 interfaces whose code v9 runs only in a workflow engine callback, by assembly and full name, with what
    /// the message says v9 runs. A class that implements several is reported with the first.
    /// </summary>
    private static readonly (string Assembly, string Name, string Runs)[] _callbacks =
    [
        ("Altinn.App.Core", "Altinn.App.Core.Features.IInstantiationProcessor", "IInstantiationProcessor.DataCreation"),
        ("Altinn.App.Core", "Altinn.App.Core.Features.Signing.ISigneeProvider", "ISigneeProvider.GetSignees"),
        (
            "Altinn.App.Core",
            "Altinn.App.Core.EFormidling.Interface.IEFormidlingMetadata",
            "IEFormidlingMetadata.GenerateEFormidlingMetadata"
        ),
        (
            "Altinn.App.Core",
            "Altinn.App.Core.EFormidling.Interface.IEFormidlingReceivers",
            "IEFormidlingReceivers.GetEFormidlingReceivers"
        ),
        (
            "Altinn.App.Clients.Fiks",
            "Altinn.App.Clients.Fiks.FiksArkiv.IFiksArkivPayloadGenerator",
            "IFiksArkivPayloadGenerator.GeneratePayload"
        ),
    ];

    private const string Added = " Added an IAuthenticationContext parameter to the constructor.";
    private const string Replaced =
        " Replaced the constructor's IHttpContextAccessor parameter with an IAuthenticationContext.";
    private const string Removed =
        " Removed the constructor's IHttpContextAccessor parameter, which nothing else used.";

    public MigrationResult Apply(CSharpSourceScanner scanner)
    {
        var constructed = new Lazy<IReadOnlySet<INamedTypeSymbol>>(() => ConstructedTypes(scanner));
        var plans = scanner.Files.SelectMany(file => Plans(file, constructed)).ToList();
        if (plans.Count == 0)
            return new MigrationResult();

        var rewrites = plans
            .GroupBy(static plan => plan.File)
            .Select(static file => (File: file.Key, Root: Rewrite(file.Key.Root, [.. file])))
            .ToList();

        // A file not saved as UTF-8 takes only edits that keep it ASCII. The scanner then records the encoding to-do
        // without changing the file, so its rewrites are not reported as done.
        var blocked = rewrites
            .Where(static rewrite =>
                !rewrite.File.IsUtf8 && !AsciiSourceEdits.TryRewrite(rewrite.File, rewrite.Root, out _)
            )
            .Select(static rewrite => rewrite.File)
            .ToHashSet();

        var findings = plans
            .Where(plan => !blocked.Contains(plan.File))
            .SelectMany(static plan =>
                plan.Reads.Select(
                    (read, index) => (plan.File, Read: read, Text: Rewritten(plan.Runs) + (index == 0 ? plan.Note : ""))
                )
            )
            .OrderBy(static rewrite => rewrite.File.RelativePath.Replace('\\', '/'), StringComparer.Ordinal)
            .ThenBy(static rewrite => rewrite.Read.Expression.SpanStart)
            .Select(static rewrite =>
            {
                var location = rewrite.File.At(rewrite.Read.Expression);
                return UpgradeFinding.Warning(
                    "csharp.rewrite.readUserIdFromAuthenticationContext",
                    $"{location.Format()}: {rewrite.Text}",
                    [location.Evidence(rewrite.Read.Method)]
                );
            })
            .ToArray();

        foreach (var (file, root) in rewrites)
        {
            scanner.Update(file, root);
        }

        return new MigrationResult(findings: findings);
    }

    private static string Rewritten(string runs) =>
        "now reads the user id from IAuthenticationContext instead of the HTTP context. v9 runs "
        + runs
        + " in a workflow engine callback, whose HTTP context holds no user.";

    private static IEnumerable<Plan> Plans(ScannedCSharpFile file, Lazy<IReadOnlySet<INamedTypeSymbol>> constructed) =>
        file.SemanticModel is { } model
            ? file
                .Root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .Select(declaration => Plan.Of(file, model, declaration, constructed))
                .OfType<Plan>()
            : [];

    /// <summary>
    /// The app's types that it constructs with <c>new</c> or through <c>ActivatorUtilities</c>, or derives from, whose
    /// constructors must stay.
    /// </summary>
    private static HashSet<INamedTypeSymbol> ConstructedTypes(CSharpSourceScanner scanner)
    {
        var types = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var file in scanner.Files)
        {
            if (file.SemanticModel is not { } model)
            {
                continue;
            }

            foreach (var node in file.Root.DescendantNodes())
            {
                var type = node switch
                {
                    BaseObjectCreationExpressionSyntax creation => model.GetTypeInfo(creation).Type,
                    BaseTypeSyntax baseType => model.GetTypeInfo(baseType.Type).Type,
                    InvocationExpressionSyntax invocation => ActivatedType(model, invocation),
                    _ => null,
                };
                if (type is INamedTypeSymbol named)
                {
                    types.Add(named.OriginalDefinition);
                }
            }
        }

        return types;
    }

    /// <summary>
    /// The type an <c>ActivatorUtilities</c> call constructs, named by its type argument or with <c>typeof</c>. The
    /// call may pass constructor arguments of its own, such as the accessor, which a changed constructor would no
    /// longer take.
    /// </summary>
    private static ITypeSymbol? ActivatedType(SemanticModel model, InvocationExpressionSyntax invocation) =>
        model.GetOperation(invocation) is IInvocationOperation operation
        && operation.TargetMethod.ContainingType.ToDisplayString() == ActivatorUtilitiesName
            ? operation.TargetMethod.TypeArguments.FirstOrDefault()
                ?? operation
                    .Arguments.Select(static argument => argument.Value)
                    .OfType<ITypeOfOperation>()
                    .FirstOrDefault()
                    ?.TypeOperand
            : null;

    private static CompilationUnitSyntax Rewrite(CompilationUnitSyntax root, IReadOnlyList<Plan> plans)
    {
        var replacements = plans.SelectMany(static plan => plan.Replacements).ToList();
        var insertions = plans.SelectMany(static plan => plan.Insertions).ToList();
        var removals = plans.SelectMany(static plan => plan.Removals).ToList();
        var followers = removals.Select(Follower).OfType<SyntaxNode>().ToList();
        var tracked = root.TrackNodes(
            replacements
                .Select(static replacement => replacement.Key)
                .Concat(insertions.Select(static insertion => insertion.After))
                .Concat(removals)
                .Concat(followers)
        );

        var current = replacements.ToDictionary(pair => Current(tracked, pair.Key), static pair => pair.Value);
        var rewritten = tracked.ReplaceNodes(current.Keys, (original, _) => current[original]);
        foreach (var (after, node) in insertions)
        {
            rewritten = rewritten.InsertNodesAfter(Current(rewritten, after), [node]);
        }

        rewritten =
            rewritten.RemoveNodes(
                removals.Select(node => Current(rewritten, node)),
                SyntaxRemoveOptions.KeepUnbalancedDirectives
            ) ?? throw new InvalidOperationException("Failed to remove the IHttpContextAccessor");
        return rewritten.ReplaceNodes(
            followers.Select(rewritten.GetCurrentNode).OfType<SyntaxNode>(),
            static (_, node) => node.WithLeadingTrivia(WithoutBlankLines(node.GetLeadingTrivia()))
        );
    }

    /// <summary>
    /// The member or statement after <paramref name="removed"/> when it comes first after an opening brace, which
    /// would otherwise start with a blank line.
    /// </summary>
    private static SyntaxNode? Follower(SyntaxNode removed) =>
        removed.GetFirstToken().GetPreviousToken().IsKind(SyntaxKind.OpenBraceToken)
            ? removed.Parent?.ChildNodes().SkipWhile(node => node != removed).Skip(1).FirstOrDefault()
            : null;

    /// <summary>
    /// The trivia without the blank lines it starts with.
    /// </summary>
    private static SyntaxTriviaList WithoutBlankLines(SyntaxTriviaList trivia)
    {
        var start = 0;
        for (var index = 0; index < trivia.Count; index++)
        {
            if (trivia[index].IsKind(SyntaxKind.EndOfLineTrivia))
            {
                start = index + 1;
            }
            else if (!trivia[index].IsKind(SyntaxKind.WhitespaceTrivia))
            {
                break;
            }
        }

        return SyntaxFactory.TriviaList(trivia.Skip(start));
    }

    private static SyntaxNode Current(CompilationUnitSyntax root, SyntaxNode original) =>
        root.GetCurrentNode(original) ?? throw new InvalidOperationException("The rewrite lost track of a node");

    /// <summary>
    /// The rewrite of one class: its reads, and the edits that give it the <c>IAuthenticationContext</c> and remove
    /// the accessor.
    /// </summary>
    private sealed class Plan
    {
        private Plan(ScannedCSharpFile file, string runs, IReadOnlyList<Read> reads)
        {
            File = file;
            Runs = runs;
            Reads = reads;
        }

        public ScannedCSharpFile File { get; }

        /// <summary>
        /// What v9 runs the class's code for, as the message names it.
        /// </summary>
        public string Runs { get; }

        /// <summary>
        /// The reads, in the order of the file.
        /// </summary>
        public IReadOnlyList<Read> Reads { get; }

        /// <summary>
        /// How the constructor changed, said with the first read; empty when it did not.
        /// </summary>
        public string Note { get; private set; } = "";

        public Dictionary<SyntaxNode, SyntaxNode> Replacements { get; } = [];

        public List<(SyntaxNode After, SyntaxNode Node)> Insertions { get; } = [];

        public List<SyntaxNode> Removals { get; } = [];

        public static Plan? Of(
            ScannedCSharpFile file,
            SemanticModel model,
            ClassDeclarationSyntax declaration,
            Lazy<IReadOnlySet<INamedTypeSymbol>> constructed
        )
        {
            if (
                model.GetDeclaredSymbol(declaration) is not { } type
                || CallbackOf(type) is not { } runs
                || type.DeclaringSyntaxReferences.Length != 1
                || declaration
                    .DescendantTrivia(descendIntoTrivia: true)
                    .Any(static trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
            )
            {
                return null;
            }

            var constructors = declaration
                .Members.OfType<ConstructorDeclarationSyntax>()
                .Where(static constructor => !constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
                .ToList();
            if (constructors.Count + (declaration.ParameterList is null ? 0 : 1) > 1)
            {
                return null;
            }

            // A parameter added after an optional one, or in its place, would have to be optional too.
            var constructor = constructors.SingleOrDefault();
            var parameters = constructor?.ParameterList ?? declaration.ParameterList;
            if (parameters?.Parameters.Any(static parameter => parameter.Default is not null) == true)
            {
                return null;
            }

            var reads = declaration
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Select(invocation => Read.Of(model, type, declaration, invocation))
                .OfType<Read>()
                .ToList();
            var accessor = reads.FirstOrDefault()?.Accessor;
            if (
                accessor is null
                || reads.Any(read => !Equal(read.Accessor, accessor))
                || IsDeclaredWithOthers(accessor)
            )
            {
                return null;
            }

            // The constructor stays as it is when the app calls it.
            var wiring = constructed.Value.Contains(type) ? null : Wiring.Of(model, declaration, constructor, accessor);
            var plan = new Plan(file, runs, reads);
            string dependency;
            if (ExistingDependency(model, type, declaration, constructor) is { } existing)
            {
                dependency = Identifier(existing.Name);
                if (reads.Any(read => !Binds(model, read.Expression, existing.Name, existing)))
                {
                    return null;
                }

                if (wiring is not null && wiring.IsUnusedAfter(model, declaration, reads))
                {
                    plan.Remove(wiring);
                }
            }
            else if (wiring is not null && NamesAreFree(model, type, declaration))
            {
                dependency = wiring.Assignment is null ? ParameterName : FieldName;
                if (wiring.IsUnusedAfter(model, declaration, reads))
                {
                    plan.Replace(wiring);
                }
                else
                {
                    plan.Add(wiring);
                }
            }
            else
            {
                return null;
            }

            foreach (var read in reads)
            {
                plan.Replacements[read.Expression] = read.Replacement(declaration, dependency);
            }

            return plan;
        }

        /// <summary>
        /// What the message says v9 runs for the class: the first of <see cref="_callbacks"/> it implements, or
        /// <c>null</c> when it implements none.
        /// </summary>
        private static string? CallbackOf(INamedTypeSymbol type) =>
            _callbacks
                .Where(callback =>
                    type.AllInterfaces.Any(contract =>
                        contract.ToDisplayString() == callback.Name
                        && contract.ContainingAssembly?.Name == callback.Assembly
                    )
                )
                .Select(static callback => callback.Runs)
                .FirstOrDefault();

        /// <summary>
        /// Adds the parameter after the accessor's, and the field and its assignment after the accessor's.
        /// </summary>
        private void Add(Wiring wiring)
        {
            Replacements[wiring.Parameters] = WithParameterAfter(wiring.Parameters, wiring.Parameter, NewParameter());
            if (wiring.Member is not null && wiring.Assignment is not null)
            {
                Insertions.Add((wiring.Member, OnTheLineAfter(NewField(), wiring.Member)));
                Insertions.Add((wiring.Assignment, OnTheLineAfter(NewAssignment(), wiring.Assignment)));
            }

            Note = Added;
        }

        /// <summary>
        /// Replaces the accessor's parameter, field and assignment with those of the new dependency.
        /// </summary>
        private void Replace(Wiring wiring)
        {
            Replacements[wiring.Parameter] = NewParameter().WithTriviaFrom(wiring.Parameter);
            if (wiring.Member is not null && wiring.Assignment is not null)
            {
                Replacements[wiring.Member] = NewField().WithTriviaFrom(wiring.Member);
                Replacements[wiring.Assignment] = NewAssignment().WithTriviaFrom(wiring.Assignment);
            }
            else if (wiring.Member is not null)
            {
                Removals.Add(wiring.Member);
            }

            Note = Replaced;
        }

        /// <summary>
        /// Removes the accessor's parameter, and its field and assignment.
        /// </summary>
        private void Remove(Wiring wiring)
        {
            Replacements[wiring.Parameters] = WithoutParameter(wiring.Parameters, wiring.Parameter);
            Removals.AddRange(new SyntaxNode?[] { wiring.Member, wiring.Assignment }.OfType<SyntaxNode>());
            Note = Removed;
        }

        /// <summary>
        /// The class's own <c>IAuthenticationContext</c>: an instance field or readable property it declares that is
        /// set once the class is constructed, or a primary constructor parameter.
        /// </summary>
        private static ISymbol? ExistingDependency(
            SemanticModel model,
            INamedTypeSymbol type,
            ClassDeclarationSyntax declaration,
            ConstructorDeclarationSyntax? constructor
        )
        {
            var members = type.GetMembers()
                .Where(static member => !member.IsStatic && !member.IsImplicitlyDeclared)
                .Where(static member =>
                    member switch
                    {
                        IFieldSymbol field => Is(field.Type, AuthenticationContextName),
                        IPropertySymbol { GetMethod: not null, Parameters: [] } property => Is(
                            property.Type,
                            AuthenticationContextName
                        ),
                        _ => false,
                    }
                )
                .Where(member => IsSet(model, member, constructor));
            var parameters = (declaration.ParameterList?.Parameters ?? [])
                .Select(parameter => model.GetDeclaredSymbol(parameter))
                .OfType<IParameterSymbol>()
                .Where(static parameter => Is(parameter.Type, AuthenticationContextName));
            return members.Concat(parameters).FirstOrDefault();
        }

        /// <summary>
        /// Whether the field or property has a value once the class is constructed: its declaration initializes it
        /// with something other than <c>null</c>, or the constructor assigns it one of its parameters.
        /// </summary>
        private static bool IsSet(SemanticModel model, ISymbol member, ConstructorDeclarationSyntax? constructor) =>
            (Initializer(member) is { } initializer && !model.GetConstantValue(initializer.Value).HasValue)
            || (
                constructor is not null
                && Wiring.AssignmentOf(model, constructor, member, AuthenticationContextName) is not null
            );

        /// <summary>
        /// Whether the names of the new field and parameter are free: nothing in the class is spelled like them, and it
        /// inherits no member by them.
        /// </summary>
        private static bool NamesAreFree(SemanticModel model, INamedTypeSymbol type, ClassDeclarationSyntax declaration)
        {
            string[] names = [FieldName, ParameterName];
            return !declaration
                    .DescendantTokens()
                    .Any(token => token.IsKind(SyntaxKind.IdentifierToken) && names.Contains(token.ValueText))
                && names.All(name => model.LookupSymbols(declaration.OpenBraceToken.Span.End, type, name).IsEmpty);
        }

        /// <summary>
        /// Whether <paramref name="name"/> means <paramref name="symbol"/> where the read is.
        /// </summary>
        private static bool Binds(SemanticModel model, ExpressionSyntax read, string name, ISymbol symbol) =>
            Equal(
                model
                    .GetSpeculativeSymbolInfo(
                        read.SpanStart,
                        SyntaxFactory.IdentifierName(name),
                        SpeculativeBindingOption.BindAsExpression
                    )
                    .Symbol,
                symbol
            );

        /// <summary>
        /// <paramref name="name"/> as it is written in code: with <c>@</c> when it is a keyword, as in <c>@event</c>,
        /// or a contextual one, such as <c>await</c>, which an async method would read as the keyword.
        /// </summary>
        private static string Identifier(string name) =>
            SyntaxFacts.GetKeywordKind(name) is SyntaxKind.None
            && SyntaxFacts.GetContextualKeywordKind(name) is SyntaxKind.None
                ? name
                : "@" + name;

        /// <summary>
        /// Whether the accessor is a field declared together with others, as in <c>IHttpContextAccessor _a, _b;</c>,
        /// whose declaration the rewrite would replace or remove as a whole.
        /// </summary>
        private static bool IsDeclaredWithOthers(ISymbol accessor) =>
            Declaration(accessor)?.Parent is VariableDeclarationSyntax { Variables.Count: > 1 };

        private static ParameterSyntax NewParameter() =>
            WithReferences(
                SyntaxFactory.ParseParameterList($"(global::{AuthenticationContextName} {ParameterName})")
            ).Parameters[0];

        private static MemberDeclarationSyntax NewField() =>
            WithReferences(
                SyntaxFactory.ParseMemberDeclaration(
                    $"private readonly global::{AuthenticationContextName} {FieldName};"
                ) ?? throw new InvalidOperationException("The field does not parse")
            );

        private static StatementSyntax NewAssignment() =>
            SyntaxFactory.ParseStatement($"{FieldName} = {ParameterName};");

        /// <summary>
        /// <paramref name="node"/> laid out to follow <paramref name="previous"/>: with its indentation, and ending
        /// the line as it does.
        /// </summary>
        private static T OnTheLineAfter<T>(T node, SyntaxNode previous)
            where T : SyntaxNode
        {
            var trailing = previous.GetTrailingTrivia();
            var end = trailing.Count > 0 ? trailing[^1] : default;
            return node.WithLeadingTrivia(Indentation(previous))
                .WithTrailingTrivia(end.IsKind(SyntaxKind.EndOfLineTrivia) ? end : SyntaxFactory.Space);
        }

        /// <summary>
        /// The whitespace that ends the leading trivia of <paramref name="node"/>.
        /// </summary>
        private static SyntaxTriviaList Indentation(SyntaxNode node) =>
            SyntaxFactory.TriviaList(
                node.GetLeadingTrivia()
                    .Reverse()
                    .TakeWhile(static trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                    .Reverse()
            );

        /// <summary>
        /// The list with <paramref name="added"/> after <paramref name="anchor"/>, laid out like it.
        /// </summary>
        private static ParameterListSyntax WithParameterAfter(
            ParameterListSyntax list,
            ParameterSyntax anchor,
            ParameterSyntax added
        )
        {
            var items = list.Parameters.GetWithSeparators().ToList();
            var index = items.IndexOf(anchor);
            added = added.WithLeadingTrivia(Indentation(anchor)).WithTrailingTrivia(anchor.GetTrailingTrivia());
            if (index + 1 < items.Count)
            {
                items.InsertRange(index + 2, [added, items[index + 1]]);
            }
            else
            {
                var end = anchor.GetTrailingTrivia();
                var separator = SyntaxFactory.Token(
                    SyntaxTriviaList.Empty,
                    SyntaxKind.CommaToken,
                    end.Any(SyntaxKind.EndOfLineTrivia) ? end : SyntaxFactory.TriviaList(SyntaxFactory.Space)
                );
                items[index] = anchor.WithTrailingTrivia();
                items.AddRange([separator, added]);
            }

            return list.WithParameters(SyntaxFactory.SeparatedList<ParameterSyntax>(items));
        }

        /// <summary>
        /// The list without <paramref name="removed"/>, the rest laid out as they were.
        /// </summary>
        private static ParameterListSyntax WithoutParameter(ParameterListSyntax list, ParameterSyntax removed)
        {
            var items = list.Parameters.GetWithSeparators().ToList();
            var index = items.IndexOf(removed);
            if (index + 1 < items.Count)
            {
                items.RemoveRange(index, 2);
            }
            else if (index > 0 && items[index - 2].AsNode() is { } previous)
            {
                items[index - 2] = previous.WithTrailingTrivia(removed.GetTrailingTrivia());
                items.RemoveRange(index - 1, 2);
            }
            else
            {
                items.Clear();
            }

            return list.WithParameters(SyntaxFactory.SeparatedList<ParameterSyntax>(items));
        }
    }

    /// <summary>
    /// Where the accessor comes from: the constructor parameter it is, or that the field or property is assigned or
    /// initialized from.
    /// </summary>
    /// <param name="Parameters">The parameters of the constructor, or of the primary constructor.</param>
    /// <param name="Parameter">The accessor's parameter.</param>
    /// <param name="Member">The accessor's field or property declaration; <c>null</c> when it is the parameter.</param>
    /// <param name="Assignment">The assignment in the constructor; <c>null</c> in a primary constructor.</param>
    private sealed record Wiring(
        ParameterListSyntax Parameters,
        ParameterSyntax Parameter,
        MemberDeclarationSyntax? Member,
        StatementSyntax? Assignment
    )
    {
        public static Wiring? Of(
            SemanticModel model,
            ClassDeclarationSyntax declaration,
            ConstructorDeclarationSyntax? constructor,
            ISymbol accessor
        )
        {
            if (accessor is IParameterSymbol)
            {
                return declaration.ParameterList is { } primary && Declaration(accessor) is ParameterSyntax parameter
                    ? new Wiring(primary, parameter, Member: null, Assignment: null)
                    : null;
            }

            var member = Declaration(accessor) switch
            {
                VariableDeclaratorSyntax declarator => declarator.Parent?.Parent as FieldDeclarationSyntax,
                PropertyDeclarationSyntax property => (MemberDeclarationSyntax)property,
                _ => null,
            };
            if (member is null)
            {
                return null;
            }

            if (declaration.ParameterList is { } parameters)
            {
                return
                    Initializer(accessor) is { } initializer
                    && ParameterOf(model, initializer.Value, parameters, AccessorTypeName) is { } captured
                    ? new Wiring(parameters, captured, member, Assignment: null)
                    : null;
            }

            return
                constructor is not null && AssignmentOf(model, constructor, accessor, AccessorTypeName) is { } assigned
                ? new Wiring(constructor.ParameterList, assigned.Parameter, member, assigned.Statement)
                : null;
        }

        /// <summary>
        /// The statement of <paramref name="constructor"/> that assigns <paramref name="member"/> one of its parameters
        /// of the type <paramref name="typeName"/>, as <c>_member = parameter</c> or <c>this._member = parameter</c>,
        /// and that parameter.
        /// </summary>
        public static (StatementSyntax Statement, ParameterSyntax Parameter)? AssignmentOf(
            SemanticModel model,
            ConstructorDeclarationSyntax constructor,
            ISymbol member,
            string typeName
        )
        {
            foreach (var statement in constructor.Body?.Statements.OfType<ExpressionStatementSyntax>() ?? [])
            {
                if (
                    statement.Expression is AssignmentExpressionSyntax assignment
                    && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    && IsOwnMember(assignment.Left)
                    && Equal(model.GetSymbolInfo(assignment.Left).Symbol, member)
                    && ParameterOf(model, assignment.Right, constructor.ParameterList, typeName) is { } assigned
                )
                {
                    return (statement, assigned);
                }
            }

            return null;
        }

        /// <summary>
        /// Whether nothing in the class uses the accessor once the reads are rewritten: a private member that only
        /// its assignment or initializer refers to, with a parameter only that refers to, or a parameter nothing else
        /// refers to.
        /// </summary>
        public bool IsUnusedAfter(SemanticModel model, ClassDeclarationSyntax declaration, IReadOnlyList<Read> reads)
        {
            if (model.GetDeclaredSymbol(Parameter) is not { } parameter)
            {
                return false;
            }

            var accessor = reads[0].Accessor;
            var rewritten = reads
                .Select(static read => read.Expression)
                .Concat(new SyntaxNode?[] { Assignment, Member }.OfType<SyntaxNode>())
                .ToList();
            return accessor.DeclaredAccessibility is Accessibility.Private or Accessibility.NotApplicable
                && References(model, declaration, accessor)
                    .Concat(References(model, declaration, parameter))
                    .All(name => rewritten.Any(node => node.Span.Contains(name.Span)));
        }

        /// <summary>
        /// Whether <paramref name="member"/> is written as a member of the instance itself, <c>_member</c> or
        /// <c>this._member</c>, rather than of what an expression gives, such as a call, which must still run.
        /// </summary>
        private static bool IsOwnMember(ExpressionSyntax member) =>
            member is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax };

        /// <summary>
        /// The parameter of <paramref name="parameters"/> of the type <paramref name="typeName"/> the value is,
        /// possibly guarded with <c>?? throw</c>.
        /// </summary>
        private static ParameterSyntax? ParameterOf(
            SemanticModel model,
            ExpressionSyntax value,
            ParameterListSyntax parameters,
            string typeName
        )
        {
            if (
                value is BinaryExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.CoalesceExpression,
                    Right: ThrowExpressionSyntax
                } guard
            )
            {
                value = guard.Left;
            }

            return
                value is IdentifierNameSyntax
                && model.GetSymbolInfo(value).Symbol is IParameterSymbol symbol
                && Is(symbol.Type, typeName)
                && Declaration(symbol) is ParameterSyntax parameter
                && parameters.Parameters.Contains(parameter)
                ? parameter
                : null;
        }

        private static IEnumerable<IdentifierNameSyntax> References(
            SemanticModel model,
            ClassDeclarationSyntax declaration,
            ISymbol symbol
        ) =>
            declaration
                .DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name =>
                    name.Identifier.ValueText == symbol.Name && Equal(model.GetSymbolInfo(name).Symbol, symbol)
                );
    }

    /// <summary>
    /// What a read gives, and so what its replacement must give.
    /// </summary>
    private enum Shape
    {
        /// <summary>
        /// The user id as an <c>int?</c>, or <c>null</c>, as <c>GetUserIdAsInt</c> gives it.
        /// </summary>
        IntOrNull,

        /// <summary>
        /// The user id as an <c>int</c>, or 0, as <c>AuthenticationHelper.GetUserId</c> gives it.
        /// </summary>
        IntOrZero,

        /// <summary>
        /// The user id claim's value, the user id in decimal digits, or <c>null</c>.
        /// </summary>
        DigitsOrNull,
    }

    /// <summary>
    /// A read of the user id through the accessor, as a whole: from the accessor to the call, or to the claim's
    /// value, with every conditional access between them, and the name of the method it calls.
    /// </summary>
    private sealed record Read(ExpressionSyntax Expression, ISymbol Accessor, Shape Shape, string Method)
    {
        public static Read? Of(
            SemanticModel model,
            INamedTypeSymbol type,
            ClassDeclarationSyntax declaration,
            InvocationExpressionSyntax invocation
        )
        {
            if (
                Find(model, invocation) is not { } found
                || found.Context is not { } context
                || !IsProperty(model, context, AccessorTypeName, "HttpContext")
                || Receiver(context) is not { } receiver
            )
            {
                return null;
            }

            var accessorName = receiver is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access
                ? access.Name
                : receiver;
            var read = found.Start;
            while (read.Parent is ConditionalAccessExpressionSyntax conditional && conditional.WhenNotNull == read)
            {
                read = conditional;
            }

            return
                accessorName is IdentifierNameSyntax
                && model.GetSymbolInfo(accessorName).Symbol is { } accessor
                && IsAccessor(accessor, type)
                && read.Span.Contains(accessorName.Span)
                && IsInInstanceMember(read, declaration)
                && !IsInExpressionTree(model, read)
                && model.GetOperation(read)?.Parent is not IExpressionStatementOperation
                ? new Read(
                    read,
                    accessor,
                    found.Shape,
                    CSharpSemanticQueries.InvokedName(invocation)?.Identifier.Text ?? ""
                )
                : null;
        }

        /// <summary>
        /// Where the read of the user id through <paramref name="invocation"/> starts, the HTTP context it reads it
        /// from, and what it gives; <c>null</c> when the invocation reads something else.
        /// </summary>
        private static (ExpressionSyntax Start, ExpressionSyntax? Context, Shape Shape)? Find(
            SemanticModel model,
            InvocationExpressionSyntax invocation
        )
        {
            var method = model.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
            var arguments = invocation.ArgumentList.Arguments;
            if (
                IsMethod(method?.ReducedFrom, ClaimsPrincipalExtensionsName, "GetUserIdAsInt")
                && CSharpSemanticQueries.IsAltinnAppSymbol(method)
                && arguments.Count == 0
            )
            {
                return (invocation, ContextOfUser(model, invocation), Shape.IntOrNull);
            }

            if (
                IsMethod(method, AuthenticationHelperName, "GetUserId")
                && CSharpSemanticQueries.IsAltinnAppSymbol(method)
                && arguments.Count == 1
            )
            {
                var context = Unwrapped(arguments[0].Expression);
                return (
                    invocation,
                    context is ConditionalAccessExpressionSyntax conditional ? conditional.WhenNotNull : context,
                    Shape.IntOrZero
                );
            }

            if (
                IsMethod(method?.ReducedFrom, PrincipalExtensionsName, "FindFirstValue")
                && IsUserIdClaim(model, arguments)
            )
            {
                return (invocation, ContextOfUser(model, invocation), Shape.DigitsOrNull);
            }

            // The claim's value, read only where the claim is found: FindFirst(...)?.Value.
            var access = invocation.Parent as ConditionalAccessExpressionSyntax;
            var value = access?.WhenNotNull as MemberBindingExpressionSyntax;
            return
                IsMethod(method, ClaimsPrincipalName, "FindFirst")
                && IsUserIdClaim(model, arguments)
                && access is not null
                && access.Expression == invocation
                && value is not null
                && IsProperty(model, value, ClaimName, "Value")
                ? (access, ContextOfUser(model, invocation), Shape.DigitsOrNull)
                : null;
        }

        /// <summary>
        /// Whether <paramref name="method"/> is the method <paramref name="name"/> of the type
        /// <paramref name="typeName"/>.
        /// </summary>
        private static bool IsMethod(IMethodSymbol? method, string typeName, string name) =>
            method is not null && method.Name == name && method.ContainingType.ToDisplayString() == typeName;

        /// <summary>
        /// Whether the one argument is the type of the user id claim, as a constant such as
        /// <c>AltinnCoreClaimTypes.UserId</c> or the string itself.
        /// </summary>
        private static bool IsUserIdClaim(SemanticModel model, SeparatedSyntaxList<ArgumentSyntax> arguments) =>
            arguments.Count == 1
            && model.GetConstantValue(arguments[0].Expression) is { HasValue: true, Value: UserIdClaimType };

        /// <summary>
        /// The HTTP context whose <c>User</c> the method is called on.
        /// </summary>
        private static ExpressionSyntax? ContextOfUser(SemanticModel model, InvocationExpressionSyntax invocation) =>
            Receiver(invocation.Expression) is { } user && IsProperty(model, user, HttpContextTypeName, "User")
                ? Receiver(user)
                : null;

        /// <summary>
        /// The switch that replaces the read, on the dependency named <paramref name="dependency"/>, laid out as
        /// <see cref="Layout"/> says, and in parentheses where its parent needs them. In place of a read that gives 0
        /// without a user id, it falls back to 0, and in place of the claim's value, it gives the id's digits.
        /// </summary>
        public ExpressionSyntax Replacement(ClassDeclarationSyntax declaration, string dependency)
        {
            var (indentation, unit, newLine) = Layout();
            var taken = TakenNames(declaration);
            var user = Free("user", taken);
            var app = Free("app", taken);
            var arms = string.Concat(
                $"{indentation}{unit}global::{AuthenticatedName}.User {user} => {user}.UserId,{newLine}",
                $"{indentation}{unit}global::{AuthenticatedName}.App {app} => ",
                $"({app}.OnBehalfOf as global::{InitiatingClientName}.User)?.UserId,{newLine}",
                $"{indentation}{unit}_ => null,{newLine}"
            );
            var userId = $"{dependency}.Current switch{newLine}{indentation}{{{newLine}{arms}{indentation}}}";
            var replacement = WithReferences(
                SyntaxFactory.ParseExpression(
                    Shape switch
                    {
                        Shape.IntOrZero => $"({userId}) ?? 0",
                        Shape.DigitsOrNull => $"({userId})?.ToString(global::{CultureInfoName}.InvariantCulture)",
                        _ => userId,
                    }
                )
            );
            return (
                NeedsParentheses(Expression) ? SyntaxFactory.ParenthesizedExpression(replacement) : replacement
            ).WithTriviaFrom(Expression);
        }

        /// <summary>
        /// How the switch is laid out: the indentation of the line the read starts on, the unit its arms are indented
        /// by more, and the file's line break. In a hole of a <c>$"..."</c> string, which takes no line break before
        /// C# 11, it is on one line.
        /// </summary>
        private (string Indentation, string Unit, string NewLine) Layout()
        {
            if (
                Expression
                    .Ancestors()
                    .OfType<InterpolationSyntax>()
                    .Any(static hole =>
                        hole.Parent
                            is InterpolatedStringExpressionSyntax
                            {
                                StringStartToken.RawKind: (int)SyntaxKind.InterpolatedStringStartToken
                            }
                    )
            )
            {
                return ("", "", " ");
            }

            var text = Expression.SyntaxTree.GetText();
            var line = text.Lines.GetLineFromPosition(Expression.SpanStart).ToString();
            var indentation = line[..(line.Length - line.TrimStart().Length)];
            var newLine = Expression
                .SyntaxTree.GetRoot()
                .DescendantTrivia()
                .FirstOrDefault(static trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                .ToString()
                is { Length: > 0 } found
                ? found
                : "\n";
            return (indentation, indentation.Contains('\t') ? "\t" : "    ", newLine);
        }

        /// <summary>
        /// The names the switch's variables must not take: those used in the member, and the class's parameters.
        /// </summary>
        private HashSet<string> TakenNames(ClassDeclarationSyntax declaration)
        {
            var member = Expression.Ancestors().OfType<MemberDeclarationSyntax>().First();
            return member
                .DescendantTokens()
                .Where(static token => token.IsKind(SyntaxKind.IdentifierToken))
                .Select(static token => token.ValueText)
                .Concat(
                    (declaration.ParameterList?.Parameters ?? []).Select(static parameter =>
                        parameter.Identifier.ValueText
                    )
                )
                .ToHashSet(StringComparer.Ordinal);
        }

        private static string Free(string name, HashSet<string> taken)
        {
            var candidate = name;
            var number = 1;
            while (taken.Contains(candidate))
            {
                number++;
                candidate = name + number;
            }

            return candidate;
        }

        /// <summary>
        /// Whether the parent takes any expression there, so a switch needs no parentheses: an initializer, argument,
        /// expression body, return, assignment's value, either side of <c>??</c>, or parentheses.
        /// </summary>
        private static bool NeedsParentheses(ExpressionSyntax read) =>
            read.Parent
                is not (
                    EqualsValueClauseSyntax
                    or ArgumentSyntax
                    or ArrowExpressionClauseSyntax
                    or ReturnStatementSyntax
                    or ParenthesizedExpressionSyntax
                    or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression }
                )
            && !(read.Parent is AssignmentExpressionSyntax assignment && assignment.Right == read);

        /// <summary>
        /// The receiver of a member access or member binding, without parentheses and <c>!</c>: for a binding, the
        /// expression of the conditional access it belongs to.
        /// </summary>
        private static ExpressionSyntax? Receiver(ExpressionSyntax member) =>
            Unwrapped(
                member switch
                {
                    MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } access =>
                        access.Expression,
                    MemberBindingExpressionSyntax binding => binding
                        .Ancestors()
                        .OfType<ConditionalAccessExpressionSyntax>()
                        .FirstOrDefault(conditional => conditional.WhenNotNull.Span.Contains(binding.Span))
                        ?.Expression,
                    _ => null,
                }
            );

        /// <summary>
        /// The expression without the parentheses and <c>!</c> around it.
        /// </summary>
        private static ExpressionSyntax? Unwrapped(ExpressionSyntax? expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        expression = parenthesized.Expression;
                        break;
                    case PostfixUnaryExpressionSyntax
                    {
                        RawKind: (int)SyntaxKind.SuppressNullableWarningExpression
                    } forgiven:
                        expression = forgiven.Operand;
                        break;
                    default:
                        return expression;
                }
            }
        }

        /// <summary>
        /// Whether <paramref name="member"/> accesses or binds the property <paramref name="name"/> of the type
        /// <paramref name="typeName"/>.
        /// </summary>
        private static bool IsProperty(SemanticModel model, ExpressionSyntax member, string typeName, string name) =>
            member switch
            {
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                _ => null,
            }
                is IdentifierNameSyntax identifier
            && identifier.Identifier.ValueText == name
            && model.GetSymbolInfo(identifier).Symbol is IPropertySymbol property
            && property.ContainingType.ToDisplayString() == typeName;

        /// <summary>
        /// Whether <paramref name="symbol"/> is an <c>IHttpContextAccessor</c> instance field or auto-property that
        /// <paramref name="type"/> declares, or a parameter of its primary constructor.
        /// </summary>
        private static bool IsAccessor(ISymbol symbol, INamedTypeSymbol type) =>
            symbol switch
            {
                IFieldSymbol field => !field.IsStatic
                    && Equal(field.ContainingType, type)
                    && Is(field.Type, AccessorTypeName),
                IPropertySymbol property => !property.IsStatic
                    && Equal(property.ContainingType, type)
                    && Is(property.Type, AccessorTypeName)
                    && Declaration(property) is PropertyDeclarationSyntax { ExpressionBody: null } declaration
                    && declaration.AccessorList is { } accessors
                    && accessors.Accessors.All(static accessor => accessor is { Body: null, ExpressionBody: null }),
                IParameterSymbol parameter => parameter.ContainingSymbol
                    is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
                    && Equal(constructor.ContainingType, type)
                    && Declaration(constructor) is ClassDeclarationSyntax
                    && Is(parameter.Type, AccessorTypeName),
                _ => false,
            };

        /// <summary>
        /// Whether the read is in the body of an instance method, property or indexer that the class declares itself,
        /// rather than in a constructor, an initializer, a static member or a nested type.
        /// </summary>
        private static bool IsInInstanceMember(ExpressionSyntax read, ClassDeclarationSyntax declaration) =>
            read.Ancestors().OfType<MemberDeclarationSyntax>().First() switch
            {
                MethodDeclarationSyntax method => method.Parent == declaration
                    && !method.Modifiers.Any(SyntaxKind.StaticKeyword),
                BasePropertyDeclarationSyntax property => property.Parent == declaration
                    && property is PropertyDeclarationSyntax or IndexerDeclarationSyntax
                    && !property.Modifiers.Any(SyntaxKind.StaticKeyword)
                    && read.Ancestors().Any(static node => node is AccessorListSyntax or ArrowExpressionClauseSyntax),
                _ => false,
            };

        /// <summary>
        /// Whether the read may end up in an expression tree, which cannot hold a switch expression: in a lambda that
        /// becomes one, as in an <c>IQueryable</c> query, or in a query expression's clauses, whose lambdas have no
        /// syntax of their own to look at. A query over an <c>IEnumerable</c> is left alone too.
        /// </summary>
        private static bool IsInExpressionTree(SemanticModel model, ExpressionSyntax read) =>
            read.Ancestors().OfType<QueryBodySyntax>().Any()
            || read.Ancestors()
                .OfType<AnonymousFunctionExpressionSyntax>()
                .Any(function => IsExpressionType(model.GetTypeInfo(function).ConvertedType));

        /// <summary>
        /// Whether <paramref name="type"/> is <c>System.Linq.Expressions.Expression</c> or derives from it, as
        /// <c>Expression&lt;TDelegate&gt;</c> does.
        /// </summary>
        private static bool IsExpressionType(ITypeSymbol? type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current.ToDisplayString() == ExpressionTypeName)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Replaces each fully qualified type name in <paramref name="node"/> that the app may not have a using for with a
    /// generated reference: as a type, or as the receiver of a member.
    /// </summary>
    private static T WithReferences<T>(T node)
        where T : SyntaxNode
    {
        string[] types = [AuthenticationContextName, AuthenticatedName, InitiatingClientName, CultureInfoName];
        var names = node.DescendantNodes()
            .OfType<ExpressionSyntax>()
            .Where(name =>
                (name is NameSyntax or MemberAccessExpressionSyntax)
                && types.Any(type => name.ToString() == "global::" + type)
            )
            .ToList();
        return node.ReplaceNodes(
            names,
            static (original, _) =>
                GeneratedTypeReferenceFinalizer
                    .Reference(original.ToString()["global::".Length..])
                    .WithTriviaFrom(original)
        );
    }

    /// <summary>
    /// The syntax that declares <paramref name="symbol"/>, when it is declared in one place.
    /// </summary>
    private static SyntaxNode? Declaration(ISymbol symbol) =>
        symbol.DeclaringSyntaxReferences is [var reference] ? reference.GetSyntax() : null;

    /// <summary>
    /// The initializer in the declaration of the field or property <paramref name="member"/>, if it has one.
    /// </summary>
    private static EqualsValueClauseSyntax? Initializer(ISymbol member) =>
        Declaration(member) switch
        {
            VariableDeclaratorSyntax declarator => declarator.Initializer,
            PropertyDeclarationSyntax property => property.Initializer,
            _ => null,
        };

    private static bool Is(ITypeSymbol type, string name) =>
        type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() == name;

    private static bool Equal(ISymbol? symbol, ISymbol? other) => SymbolEqualityComparer.Default.Equals(symbol, other);
}
