using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// The names in the App library's v9 pipeline API that the upgrade writes. A test checks them against the library's
/// public API snapshot.
/// </summary>
internal static class PipelineApiNames
{
    public const string Namespace = "Altinn.App.Core.Features.Process";
    public const string Builder = "PipelineBuilder";
    public const string ServiceTaskVariant = "ServiceTask";
    public const string LifecycleVariant = "Lifecycle";
    public const string ServiceTaskBuilder = Builder + "." + ServiceTaskVariant;
    public const string LifecycleBuilder = Builder + "." + LifecycleVariant;
    public const string DefineExecute = "DefineExecute";
    public const string Stage = "Stage";
    public const string ExternalStage = "ExternalStage";

    /// <summary>
    /// <c>ExternalStage</c>'s parameter for the timeout, passed by name, as are <see cref="OnTimeout"/> and
    /// <see cref="Options"/>.
    /// </summary>
    public const string Timeout = "timeout";

    public const string OnTimeout = "onTimeout";
    public const string Options = "options";
    public const string StageResult = "StageResult";
    public const string ServiceTaskResult = "ServiceTaskResult";
    public const string ServiceTaskReplyResult = "ServiceTaskReplyResult";
    public const string EndTask = "EndTask";
}

/// <summary>A member of the previews that was renamed.</summary>
/// <param name="OnInstance">Whether it is read on an instance of the type, rather than through the type's name.</param>
/// <param name="Returned">
/// The type the member returned in the previews where the renamed one returns its base, or <c>null</c>.
/// </param>
internal sealed record PreviewMemberRename(
    string Type,
    string Member,
    string Renamed,
    bool OnInstance = false,
    string? Returned = null
);

/// <summary>A parameter of the previews that was renamed, which a call can name.</summary>
/// <param name="Method">The method, or the type's name for its constructor.</param>
internal sealed record PreviewParameterRename(string Type, string Method, string Parameter, string Renamed);

/// <summary>
/// The previews' pipeline and process hook API that the current one renamed or removed, each name once. The patterns
/// that find it in code a directive disables are built from it, and a test checks it against the App library's public
/// API.
/// </summary>
internal static class PreviewPipelineApi
{
    public const string Finally = "Finally";
    public const string HandleReplies = "HandleReplies";
    public const string ConcludeOnReplies = "ConcludeOnReplies";
    public const string Build = "Build";
    public const string ServiceTaskPipeline = "ServiceTaskPipeline";
    public const string ProcessTaskPipeline = "ProcessTaskPipeline";
    public const string MailboxOptions = "MailboxOptions";
    public const string MailboxClosedReason = "MailboxClosedReason";
    public const string StageExchangeResult = "StageExchangeResult";
    public const string ServiceTaskExchangeResult = "ServiceTaskExchangeResult";
    public const string ServiceTaskOpeningStageResult = "ServiceTaskOpeningStageResult";
    public const string SuccessfulServiceTaskResult = "SuccessfulServiceTaskResult";
    public const string ForwardException = "ServiceTaskReplyForwardException";
    public const string Forwarder = "IServiceTaskReplyForwarder";

    /// <summary>
    /// The previews' builder methods that the current builders lack, and the builder method that does the work of
    /// each now, or <c>null</c> for <c>Build</c>, which nothing replaces.
    /// </summary>
    public static readonly Dictionary<string, string?> RemovedBuilderMethods = new(StringComparer.Ordinal)
    {
        [Finally] = PipelineApiNames.Stage,
        [HandleReplies] = PipelineApiNames.ExternalStage,
        [ConcludeOnReplies] = PipelineApiNames.ExternalStage,
        [Build] = null,
    };

    /// <summary>The previews' types that were renamed, and their names now.</summary>
    public static readonly Dictionary<string, string> RenamedTypes = new(StringComparer.Ordinal)
    {
        ["ServiceTaskMailbox"] = "ReplyAddress",
    };

    public static readonly PreviewMemberRename[] RenamedMembers =
    [
        new(
            PipelineApiNames.ServiceTaskResult,
            "Success",
            PipelineApiNames.EndTask,
            Returned: SuccessfulServiceTaskResult
        ),
        new("ServiceTaskReplyForwardOutcome", "MailboxFull", "TooManyReplies"),
        new(ForwardException, "MailboxId", "ReplyAddressId", OnInstance: true),
    ];

    public static readonly PreviewParameterRename[] RenamedParameters =
    [
        new(Forwarder, "ForwardReply", "mailboxId", "replyAddressId"),
        new(ForwardException, ForwardException, "mailboxId", "replyAddressId"),
    ];

    /// <summary>The previews' types that the current API removed, and what to write instead.</summary>
    public static readonly Dictionary<string, string> RemovedTypes = new(StringComparer.Ordinal)
    {
        ["MailboxHandle"] =
            "Compose the send and its reply handler as one ExternalStage(send, onReply, timeout: ..., onTimeout: ...)",
        [MailboxOptions] = "Give ExternalStage the timeout as timeout:",
        [MailboxClosedReason] = "onTimeout takes only the StageContext, and runs when the timeout passes",
        [StageExchangeResult] = "A reply handler returns ServiceTaskReplyResult",
        [ServiceTaskExchangeResult] = "A reply handler returns ServiceTaskReplyResult",
        [ServiceTaskOpeningStageResult] =
            "A send returns ServiceTaskResult, and returns the result itself where it returned Conclude(result)",
        [ServiceTaskPipeline] =
            "DefineExecute returns nothing, and a method that composes part of it returns PipelineBuilder.ServiceTask",
        [ProcessTaskPipeline] =
            "DefineStart, DefineEnd and DefineAbandon return nothing, and a method that composes part of one "
            + "returns PipelineBuilder.Lifecycle",
        [SuccessfulServiceTaskResult] =
            $"Create the result with {PipelineApiNames.ServiceTaskResult}.{PipelineApiNames.EndTask}(action), and compare "
            + $"results by value, as in result == {PipelineApiNames.ServiceTaskResult}.{PipelineApiNames.EndTask}(\"reject\")",
        ["StageAwaitNextReplyResult"] =
            "A reply handler returns ServiceTaskReplyResult.AwaitNextReply(), and results compare by value, as in "
            + "result == ServiceTaskReplyResult.AwaitNextReply()",
    };

    /// <summary>
    /// The previews' result types that the current API keeps, but creates only through its factories, which return
    /// the base type, and what to write where code creates or holds one.
    /// </summary>
    public static readonly Dictionary<string, string> CreatedByFactories = new(StringComparer.Ordinal)
    {
        ["FailedServiceTaskResult"] =
            $"Create it with {PipelineApiNames.ServiceTaskResult}.FailedPermanent or FailedRetryable, and hold it as "
            + PipelineApiNames.ServiceTaskResult,
        ["DeferredServiceTaskResult"] =
            $"Create it with {PipelineApiNames.ServiceTaskResult}.Defer, and hold it as {PipelineApiNames.ServiceTaskResult}",
        ["SuccessfulHandlerResult"] = "Create it with HandlerResult.Success(), and hold it as HandlerResult",
        ["FailedHandlerResult"] =
            "Create it with HandlerResult.FailedPermanent or FailedRetryable, and hold it as HandlerResult",
    };

    private static readonly string _types = Words(RemovedTypes.Keys.Concat(RenamedTypes.Keys));

    private static readonly string _members = Words(
        RenamedMembers.Where(static m => !m.OnInstance).Select(static m => $@"{m.Type}\s*\.\s*{m.Member}")
    );

    /// <summary>A renamed member called through its type's name, or a renamed or removed type.</summary>
    public static readonly Regex MemberOrType = new(
        $"{_members}|{_types}",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>Any name above as code writes it, or <c>PipelineBuilder</c> without a variant.</summary>
    public static readonly Regex AnyName = new(
        $@"\b(?:{string.Join('|', RemovedBuilderMethods.Keys)})\s*\(|"
            + $@"\b{PipelineApiNames.Builder}\b"
            + $@"(?!\s*\.\s*(?:{PipelineApiNames.ServiceTaskVariant}|{PipelineApiNames.LifecycleVariant})\b)|"
            + $"{_members}|{_types}",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>The removed type or renamed reference found in a disabled branch.</summary>
    public static (PipelinePlace Location, string Symbol, string Text) DisabledReference(
        PipelinePlace site,
        string match
    )
    {
        var name = Regex.Replace(match, @"\s", "", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (RemovedTypes.TryGetValue(name, out var instead))
            return (site, name, $"{name} was removed. {instead}.");

        var renamed = RenamedTypes.TryGetValue(name, out var type)
            ? type
            : RenamedMembers.First(member => $"{member.Type}.{member.Member}" == name).Renamed;
        return (
            site,
            name,
            $"{name} is {renamed} now. Rename it in this code, which a preprocessor directive disables."
        );
    }

    /// <summary>Whether the name is a method of the previews' builder.</summary>
    public static bool IsBuilderMethod(string name) =>
        name == PipelineApiNames.Stage || RemovedBuilderMethods.ContainsKey(name);

    private static string Words(IEnumerable<string> names) => $@"\b(?:{string.Join('|', names)})\b";
}

/// <summary>A place in an app's C# file, counting lines from one (zero for the file as a whole).</summary>
internal readonly record struct PipelinePlace(AppPath Path, int Line)
{
    public string Format() => Line > 0 ? $"{Path}:{Line}" : $"{Path}";

    public Evidence Evidence(string symbol = "") => new(Path, Line, symbol);
}

/// <summary>
/// A working view of one C# file as the preview pipeline passes inspect and rewrite it. Re-rooting the tree on each
/// pass keeps line spans and syntax tree queries accurate without touching the opened file until the end.
/// </summary>
internal sealed class PipelineFile
{
    private SourceText? _text;

    public PipelineFile(CSharpFile source)
        : this(source.Path, source.Root, source.Semantics, source) { }

    internal PipelineFile(
        AppPath path,
        CompilationUnitSyntax root,
        SemanticModel? semantics = null,
        CSharpFile? source = null
    )
    {
        Path = path;
        Root = root;
        Semantics = semantics;
        Source = source;
    }

    public AppPath Path { get; }
    public CompilationUnitSyntax Root { get; private set; }
    public SemanticModel? Semantics { get; }
    public CSharpFile? Source { get; }
    public bool Modified { get; private set; }

    public void Update(CompilationUnitSyntax newRoot, bool trackChange = true)
    {
        var tree = Root.SyntaxTree.WithRootAndOptions(newRoot, Root.SyntaxTree.Options);
        Root = tree.GetCompilationUnitRoot();
        _text = null;
        if (trackChange)
            Modified = true;
    }

    public PipelinePlace At(SyntaxNode node) => AtPosition(node.SpanStart);

    public PipelinePlace AtPosition(int position)
    {
        _text ??= Root.SyntaxTree.GetText();
        var line = _text.Lines.GetLineFromPosition(position).LineNumber + 1;
        return new PipelinePlace(Path, line);
    }

    /// <summary>
    /// The line of the method a call names, which in a chain over several lines is not the line the chain starts on.
    /// </summary>
    public PipelinePlace CallSite(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => At(access.Name),
            MemberBindingExpressionSyntax binding => At(binding.Name),
            _ => At(invocation),
        };
}

/// <summary>
/// Which names the app declares as its own types, so that a name is taken for the Altinn one only when the app does
/// not declare it.
/// </summary>
internal sealed class PipelineTypeNames
{
    private readonly HashSet<string> _declared;

    public PipelineTypeNames(IEnumerable<CompilationUnitSyntax> roots)
    {
        _declared = roots
            .SelectMany(static root => root.DescendantNodes())
            .Select(static node =>
                node switch
                {
                    BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
                    DelegateDeclarationSyntax type => type.Identifier.ValueText,
                    _ => null,
                }
            )
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    public bool AppDeclares(string name) => _declared.Contains(name);

    /// <summary>Whether the name refers to the Altinn type of that name in the pipeline namespace.</summary>
    public bool IsAltinn(IdentifierNameSyntax name) => !AppDeclares(name.Identifier.ValueText);
}

/// <summary>Syntax predicates and trivia helpers shared across the preview pipeline rewrite units.</summary>
internal static class PipelineSyntax
{
    /// <summary>Marks a method that is reported and left as it is, so no later pass changes or reports it again.</summary>
    public static readonly SyntaxAnnotation LeftAsItIs = new("PreviewPipelines.LeftAsItIs");

    /// <summary>Marks a call whose result is held as the type the previews' member returned.</summary>
    public static readonly SyntaxAnnotation HeldAsReturned = new("PreviewPipelines.HeldAsReturned");

    /// <summary>
    /// Whether a written type is the previews' builder: <c>PipelineBuilder</c>, bare or qualified with its namespace.
    /// <c>PipelineBuilder.ServiceTask</c> and <c>PipelineBuilder.Lifecycle</c> are not, so a migrated method is left
    /// alone.
    /// </summary>
    public static bool IsBuilder(TypeSyntax? type)
    {
        // A var local gets its variant from what it holds.
        if (type is null || type.IsVar)
            return false;

        return type switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText == PipelineApiNames.Builder,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText == PipelineApiNames.Builder
                && IsBuilderNamespace(qualified.Left),
            NullableTypeSyntax nullable => IsBuilder(nullable.ElementType),
            _ => false,
        };
    }

    /// <summary>Whether the expression or name is the builder's namespace, with or without <c>global::</c>.</summary>
    public static bool IsBuilderNamespace(SyntaxNode node) =>
        node.WithoutTrivia().ToString().Replace("global::", "", StringComparison.Ordinal) == PipelineApiNames.Namespace;

    /// <summary>The type a declaration in a method writes: a return type, parameter, local or <c>out</c> variable.</summary>
    public static TypeSyntax? DeclaredType(SyntaxNode node) =>
        node switch
        {
            MethodDeclarationSyntax method => method.ReturnType,
            LocalFunctionStatementSyntax function => function.ReturnType,
            ParameterSyntax parameter => parameter.Type,
            VariableDeclarationSyntax variable => variable.Type,
            DeclarationExpressionSyntax declaration => declaration.Type,
            PropertyDeclarationSyntax property => property.Type,
            _ => null,
        } switch
        {
            NullableTypeSyntax nullable => nullable.ElementType,
            var type => type,
        };

    /// <summary>
    /// The written types in the node that are the previews' builder, at any depth, such as a type argument: each the
    /// outermost name that ends with <c>PipelineBuilder</c>, and not one that only qualifies another, such as
    /// <c>PipelineBuilder.ServiceTask</c>.
    /// </summary>
    public static IEnumerable<NameSyntax> BuilderReferences(SyntaxNode node) =>
        node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Select(BuilderReference).OfType<NameSyntax>();

    public static NameSyntax? BuilderReference(IdentifierNameSyntax identifier)
    {
        if (identifier.Identifier.ValueText != PipelineApiNames.Builder)
            return null;

        NameSyntax name = identifier;
        while (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name)
            name = qualified;

        var qualifiesAnother = name.Parent switch
        {
            QualifiedNameSyntax qualified => qualified.Left == name,
            MemberAccessExpressionSyntax => true,
            _ => false,
        };
        return !qualifiesAnother && IsBuilder(name) ? name : null;
    }

    /// <summary>
    /// Whether the name stands for a type: written as one, or as the receiver of a static member, rather than as a
    /// member's name or a qualifier of another type.
    /// </summary>
    public static bool IsTypeReference(IdentifierNameSyntax name) =>
        name.Parent switch
        {
            QualifiedNameSyntax qualified => qualified.Right == name && IsBuilderNamespace(qualified.Left),
            MemberAccessExpressionSyntax access => access.Expression == name || IsBuilderNamespace(access.Expression),
            NameColonSyntax or NameEqualsSyntax or AliasQualifiedNameSyntax => false,
            _ => true,
        };

    /// <summary>
    /// Whether the type name stands in a type test (<c>is</c>, <c>as</c>, a cast, <c>typeof</c>, a pattern or a type
    /// argument), where a type that only its factories create still compiles.
    /// </summary>
    public static bool InTypeTest(IdentifierNameSyntax name)
    {
        SyntaxNode type = name.Parent is QualifiedNameSyntax qualified && qualified.Right == name ? qualified : name;
        return type.Parent switch
        {
            BinaryExpressionSyntax binary => binary.Right == type
                && binary.Kind() is SyntaxKind.IsExpression or SyntaxKind.AsExpression,
            CastExpressionSyntax cast => cast.Type == type,
            TypeOfExpressionSyntax or TypeArgumentListSyntax or PatternSyntax => true,
            _ => false,
        };
    }

    /// <summary>Whether the expression names the Altinn type <paramref name="typeName"/>, bare or qualified.</summary>
    public static bool NamesAltinnType(SyntaxNode expression, string typeName, PipelineTypeNames names) =>
        expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText == typeName
                && names.IsAltinn(identifier),
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } access => name == typeName
                && IsBuilderNamespace(access.Expression),
            QualifiedNameSyntax { Right.Identifier.ValueText: var name } qualified => name == typeName
                && IsBuilderNamespace(qualified.Left),
            _ => false,
        };

    /// <summary>Whether trivia holds something a reader or the compiler needs: a comment, directive or disabled code.</summary>
    public static bool IsKept(SyntaxTrivia trivia) => IsDirectiveOrDisabled(trivia) || IsComment(trivia);

    public static bool IsComment(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
        || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
        || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
        || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia);

    public static bool IsDirectiveOrDisabled(SyntaxTrivia trivia) =>
        trivia.IsDirective || trivia.IsKind(SyntaxKind.DisabledTextTrivia);

    /// <summary>The trivia when it holds something to keep, otherwise none.</summary>
    public static SyntaxTriviaList Keep(IEnumerable<SyntaxTrivia> trivia)
    {
        var list = SyntaxFactory.TriviaList(trivia);
        return list.Any(IsKept) ? list : default;
    }

    /// <summary>
    /// The trivia to keep, on lines of its own: without the whitespace it ends with, and ending with a line break.
    /// </summary>
    public static SyntaxTriviaList OwnLines(IEnumerable<SyntaxTrivia> trivia)
    {
        var list = trivia.ToList();
        if (!list.Any(IsKept))
            return default;

        var lineBreak = list.LastOrDefault(static t => t.IsKind(SyntaxKind.EndOfLineTrivia));
        while (list[^1].IsKind(SyntaxKind.WhitespaceTrivia) || list[^1].IsKind(SyntaxKind.EndOfLineTrivia))
            list.RemoveAt(list.Count - 1);

        // A directive and disabled code end with their own line break.
        if (!list[^1].ToFullString().EndsWith('\n'))
            list.Add(lineBreak.IsKind(SyntaxKind.EndOfLineTrivia) ? lineBreak : SyntaxFactory.LineFeed);

        return SyntaxFactory.TriviaList(list);
    }

    /// <summary>Whether a preprocessor directive or disabled code sits between the node's tokens.</summary>
    public static bool HasInnerDirectives(SyntaxNode node) =>
        node.DescendantTrivia()
            .Any(trivia =>
                IsDirectiveOrDisabled(trivia) && trivia.SpanStart >= node.SpanStart && trivia.SpanStart < node.Span.End
            );

    public static bool HasOutArgument(InvocationExpressionSyntax invocation) =>
        invocation.ArgumentList.Arguments.Any(static argument => argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword));

    /// <summary>The argument for <paramref name="name"/>: named, or in its position.</summary>
    public static ArgumentSyntax? Argument(InvocationExpressionSyntax invocation, string name, int position)
    {
        var arguments = invocation.ArgumentList.Arguments;
        return arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == name)
            ?? (position < arguments.Count && arguments[position].NameColon is null ? arguments[position] : null);
    }

    /// <summary>The method, local function or lambda a statement returns from.</summary>
    public static SyntaxNode? OwningFunction(SyntaxNode node) =>
        node.Ancestors()
            .FirstOrDefault(static ancestor =>
                ancestor is MethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax
            );

    public static ExpressionSyntax Unwrap(ExpressionSyntax expression) =>
        expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => Unwrap(parenthesized.Expression),
            PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) =>
                Unwrap(postfix.Operand),
            _ => expression,
        };

    public static string? SimpleName(TypeSyntax? type) =>
        type switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            NullableTypeSyntax nullable => SimpleName(nullable.ElementType),
            _ => null,
        };

    public static TypeSyntax Unnullable(TypeSyntax type) =>
        type is NullableTypeSyntax nullable ? nullable.ElementType : type;

    public static string MemberName(SyntaxNode function) =>
        (function, function.Parent) switch
        {
            (MethodDeclarationSyntax method, TypeDeclarationSyntax type) =>
                $"{type.Identifier.Text}.{method.Identifier.Text}",
            (MethodDeclarationSyntax method, _) => method.Identifier.Text,
            (LocalFunctionStatementSyntax local, _) => local.Identifier.Text,
            _ => function.ToString(),
        };

    /// <summary>Whether a method can take this many arguments.</summary>
    public static bool Fits(ParameterListSyntax parameterList, int arguments)
    {
        var parameters = parameterList.Parameters;
        if (parameters.Any(static p => p.Modifiers.Any(SyntaxKind.ParamsKeyword)))
            return arguments >= parameters.Count - 1;

        return arguments >= parameters.Count(static p => p.Default is null) && arguments <= parameters.Count;
    }

    /// <summary>The calls whose result a function returns: <c>return Answer(reply);</c>, <c>=> await Answer(reply)</c>.</summary>
    public static IEnumerable<InvocationExpressionSyntax> ReturnedCalls(SyntaxNode function)
    {
        IEnumerable<ExpressionSyntax?> returned = function switch
        {
            MethodDeclarationSyntax { ExpressionBody: { } arrow } => [arrow.Expression],
            LocalFunctionStatementSyntax { ExpressionBody: { } arrow } => [arrow.Expression],
            AnonymousFunctionExpressionSyntax { ExpressionBody: { } body } => [body],
            _ => function
                .DescendantNodes()
                .OfType<ReturnStatementSyntax>()
                .Where(statement => OwningFunction(statement) == function)
                .Select(static statement => statement.Expression),
        };
        foreach (var expression in returned.OfType<ExpressionSyntax>())
        {
            var value = Unwrap(expression);
            if (value is AwaitExpressionSyntax awaited)
                value = Unwrap(awaited.Expression);

            if (
                value is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } configured,
                }
            )
            {
                value = Unwrap(configured.Expression);
            }

            if (
                value is InvocationExpressionSyntax
                {
                    Expression: SimpleNameSyntax or MemberAccessExpressionSyntax
                } call
            )
            {
                yield return call;
            }
        }
    }

    /// <summary>Whether an <c>onClosed</c> uses its <c>MailboxClosedReason</c>, its second parameter.</summary>
    public static bool UsesReason(SyntaxNode function)
    {
        var (parameters, body) = function switch
        {
            MethodDeclarationSyntax method => (method.ParameterList, (SyntaxNode?)method.Body ?? method.ExpressionBody),
            LocalFunctionStatementSyntax local => (
                local.ParameterList,
                (SyntaxNode?)local.Body ?? local.ExpressionBody
            ),
            ParenthesizedLambdaExpressionSyntax lambda => (lambda.ParameterList, lambda.Body),
            AnonymousMethodExpressionSyntax { ParameterList: { } list } anonymous => (list, anonymous.Body),
            _ => (null, null),
        };
        if (parameters?.Parameters is not [var first, var reason] || body is null)
            return false;

        // Two discards in a lambda cannot be named.
        var name = reason.Identifier.ValueText;
        if (function is AnonymousFunctionExpressionSyntax && name == "_" && first.Identifier.ValueText == "_")
            return false;

        return body.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(identifier => identifier.Identifier.ValueText == name);
    }

    /// <summary>
    /// The types the nearest declarations of the name give it, each <c>null</c> where it is declared without one: the
    /// parameters, locals, catch clauses and patterns of the innermost function or block that declares it, or else
    /// the fields, properties and primary constructor parameters of its type. <c>null</c> when nothing declares it.
    /// </summary>
    public static List<TypeSyntax?>? DeclaredTypes(IdentifierNameSyntax name)
    {
        var identifier = name.Identifier.ValueText;
        foreach (var scope in name.Ancestors())
        {
            var candidates = scope is TypeDeclarationSyntax type
                ? type
                    .Members.SelectMany(static member =>
                        member switch
                        {
                            BaseFieldDeclarationSyntax field => field.Declaration.Variables,
                            PropertyDeclarationSyntax property => (IEnumerable<SyntaxNode>)[property],
                            _ => [],
                        }
                    )
                    .Concat(type.ParameterList?.Parameters ?? [])
                : scope.DescendantNodes();
            var declared = candidates
                .Select(node => DeclaredBy(node, identifier))
                .Where(static declaration => declaration.Declares)
                .Select(static declaration => declaration.Type)
                .ToList();
            if (declared.Count > 0)
                return declared;

            if (scope is TypeDeclarationSyntax)
                return null;
        }

        return null;
    }

    private static (bool Declares, TypeSyntax? Type) DeclaredBy(SyntaxNode node, string name) =>
        node switch
        {
            ParameterSyntax parameter when parameter.Identifier.ValueText == name => (true, parameter.Type),
            VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } variable
                when variable.Identifier.ValueText == name => (true, declaration.Type),
            CatchDeclarationSyntax declaration when declaration.Identifier.ValueText == name => (
                true,
                declaration.Type
            ),
            ForEachStatementSyntax loop when loop.Identifier.ValueText == name => (true, loop.Type),
            PropertyDeclarationSyntax property when property.Identifier.ValueText == name => (true, property.Type),
            SingleVariableDesignationSyntax designation when designation.Identifier.ValueText == name => (
                true,
                designation.Parent switch
                {
                    DeclarationPatternSyntax pattern => pattern.Type,
                    RecursivePatternSyntax pattern => pattern.Type,
                    DeclarationExpressionSyntax declaration => declaration.Type,
                    _ => null,
                }
            ),
            _ => (false, null),
        };
}
