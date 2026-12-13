using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

internal sealed partial class PreviewPipelineMigration
{
    /// <summary>
    /// A member of the previews that was renamed.
    /// </summary>
    /// <param name="OnInstance">
    /// Whether it is read on an instance of the type, rather than through the type's name.
    /// </param>
    /// <param name="Returned">
    /// The type the member returned in the previews where the renamed one returns its base, or <c>null</c>.
    /// </param>
    internal sealed record MemberRename(
        string Type,
        string Member,
        string Renamed,
        bool OnInstance = false,
        string? Returned = null
    );

    /// <summary>
    /// A parameter of the previews that was renamed, which a call can name.
    /// </summary>
    /// <param name="Method">The method, or the type's name for its constructor.</param>
    internal sealed record ParameterRename(string Type, string Method, string Parameter, string Renamed);

    /// <summary>
    /// The previews' pipeline and process hook API that the current one renamed or removed, each name once. The patterns that find it
    /// in code a directive disables are built from it, and a test checks it against the App library's public API.
    /// </summary>
    internal static class PreviewApi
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
            [Finally] = PipelineApi.Stage,
            [HandleReplies] = PipelineApi.ExternalStage,
            [ConcludeOnReplies] = PipelineApi.ExternalStage,
            [Build] = null,
        };

        /// <summary>
        /// The previews' types that were renamed, and their names now.
        /// </summary>
        public static readonly Dictionary<string, string> RenamedTypes = new(StringComparer.Ordinal)
        {
            ["ServiceTaskMailbox"] = "ReplyAddress",
        };

        public static readonly MemberRename[] RenamedMembers =
        [
            new(PipelineApi.ServiceTaskResult, "Success", PipelineApi.EndTask, Returned: SuccessfulServiceTaskResult),
            new("ServiceTaskReplyForwardOutcome", "MailboxFull", "TooManyReplies"),
            new(ForwardException, "MailboxId", "ReplyAddressId", OnInstance: true),
        ];

        public static readonly ParameterRename[] RenamedParameters =
        [
            new(Forwarder, "ForwardReply", "mailboxId", "replyAddressId"),
            new(ForwardException, ForwardException, "mailboxId", "replyAddressId"),
        ];

        /// <summary>
        /// The previews' types that the current API removed, and what to write instead.
        /// </summary>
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
                $"Create the result with {PipelineApi.ServiceTaskResult}.{PipelineApi.EndTask}(action), and compare "
                + $"results by value, as in result == {PipelineApi.ServiceTaskResult}.{PipelineApi.EndTask}(\"reject\")",
            ["StageAwaitNextReplyResult"] =
                "A reply handler returns ServiceTaskReplyResult.AwaitNextReply(), and results compare by value, as in "
                + "result == ServiceTaskReplyResult.AwaitNextReply()",
        };

        /// <summary>
        /// The previews' result types that the current API keeps, but creates only through its factories, which
        /// return the base type, and what to write where code creates or holds one.
        /// </summary>
        public static readonly Dictionary<string, string> CreatedByFactories = new(StringComparer.Ordinal)
        {
            ["FailedServiceTaskResult"] =
                $"Create it with {PipelineApi.ServiceTaskResult}.FailedPermanent or FailedRetryable, and hold it as "
                + PipelineApi.ServiceTaskResult,
            ["DeferredServiceTaskResult"] =
                $"Create it with {PipelineApi.ServiceTaskResult}.Defer, and hold it as {PipelineApi.ServiceTaskResult}",
            ["SuccessfulHandlerResult"] = "Create it with HandlerResult.Success(), and hold it as HandlerResult",
            ["FailedHandlerResult"] =
                "Create it with HandlerResult.FailedPermanent or FailedRetryable, and hold it as HandlerResult",
        };

        private static readonly string _types = Words(RemovedTypes.Keys.Concat(RenamedTypes.Keys));

        private static readonly string _members = Words(
            RenamedMembers.Where(static m => !m.OnInstance).Select(static m => $@"{m.Type}\s*\.\s*{m.Member}")
        );

        /// <summary>
        /// A renamed member called through its type's name, or a renamed or removed type.
        /// </summary>
        public static readonly Regex MemberOrType = new($"{_members}|{_types}", RegexOptions.CultureInvariant);

        /// <summary>
        /// Any name above as code writes it, or <c>PipelineBuilder</c> without a variant.
        /// </summary>
        public static readonly Regex AnyName = new(
            $@"\b(?:{string.Join('|', RemovedBuilderMethods.Keys)})\s*\(|"
                + $@"\b{PipelineApi.Builder}\b"
                + $@"(?!\s*\.\s*(?:{PipelineApi.ServiceTaskVariant}|{PipelineApi.LifecycleVariant})\b)|"
                + $"{_members}|{_types}",
            RegexOptions.CultureInvariant
        );

        /// <summary>The removed type or renamed reference found in a disabled branch.</summary>
        public static (CSharpLocation Location, string Symbol, string Text) DisabledReference(
            CSharpLocation site,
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

        /// <summary>
        /// Whether the name is a method of the previews' builder.
        /// </summary>
        public static bool IsBuilderMethod(string name) =>
            name == PipelineApi.Stage || RemovedBuilderMethods.ContainsKey(name);

        private static string Words(IEnumerable<string> names) => $@"\b(?:{string.Join('|', names)})\b";
    }

    /// <summary>
    /// Which names the app declares as its own types, so that a name is taken for the Altinn one only when the app does
    /// not declare it.
    /// </summary>
    private sealed class TypeNames(IEnumerable<ScannedCSharpFile> files)
    {
        private readonly HashSet<string> _declared = files
            .SelectMany(static file => file.Root.DescendantNodes())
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

        public bool AppDeclares(string name) => _declared.Contains(name);

        /// <summary>
        /// Whether the name refers to the Altinn type of that name in the pipeline namespace.
        /// </summary>
        public bool IsAltinn(IdentifierNameSyntax name) => !AppDeclares(name.Identifier.ValueText);
    }

    /// <summary>
    /// Whether the name stands for a type: written as one, or as the receiver of a static member, rather than as a
    /// member's name or a qualifier of another type.
    /// </summary>
    private static bool IsTypeReference(IdentifierNameSyntax name) =>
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
    private static bool InTypeTest(IdentifierNameSyntax name)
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

    /// <summary>
    /// Whether the expression names the Altinn type <paramref name="typeName"/>, bare or qualified with its namespace.
    /// </summary>
    private static bool NamesAltinnType(SyntaxNode expression, string typeName, TypeNames names) =>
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

    /// <summary>
    /// Marks a call to a renamed member whose result the app holds as the type the previews' member returned, which
    /// the renamed one does not return, so that <see cref="RenameRewriter"/> leaves it and reports it. Runs before
    /// anything is rewritten, so that it sees the code as the app wrote it.
    /// </summary>
    private void MarkHeldResults(TypeNames names)
    {
        foreach (var file in _scanner.Files.ToArray())
        {
            var held = file
                .Root.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(call =>
                    call.Expression is MemberAccessExpressionSyntax access
                    && PreviewApi.RenamedMembers.Any(rename =>
                        rename is { OnInstance: false, Returned: { } returned }
                        && rename.Member == access.Name.Identifier.ValueText
                        && NamesAltinnType(access.Expression, rename.Type, names)
                        && IsHeldAs(call, returned)
                    )
                )
                .ToList();
            if (held.Count > 0)
            {
                _scanner.Update(
                    file,
                    file.Root.ReplaceNodes(held, static (_, call) => call.WithAdditionalAnnotations(_heldAsReturned))
                );
            }
        }
    }

    /// <summary>
    /// Makes the renames that mean the same wherever they stand, and reports them per file, with each call
    /// <see cref="MarkHeldResults"/> marked and each creation of a type that cannot be created now, which it leaves as
    /// they are.
    /// </summary>
    private void RenameEverywhere(ScannedCSharpFile file, TypeNames names, List<UpgradeFinding> findings)
    {
        var rewriter = new RenameRewriter(file, names);
        var renamed = MethodRewriter.Kept(rewriter.Visit(file.Root), file.Root);
        foreach (var call in rewriter.Left)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.preview.heldResult",
                    $"{call.Location.Format()}: {call.Type}.{call.Member} returned the {call.ReturnType} this code holds, so it was left as "
                        + $"it is. {call.Type}.{call.Replacement} returns a {call.Type}: keep what you read "
                        + "from the result in a variable of its own.",
                    [call.Location.Evidence($"{call.Type}.{call.Member}")]
                )
            );
        }

        if (rewriter.Renamed.Count == 0)
        {
            return;
        }

        _scanner.Update(file, renamed);
        findings.Add(
            UpgradeFinding.Changed(
                "csharp.rewrite.preview.rename",
                $"{file.RelativePath}: {string.Join(", ", rewriter.Renamed.Select(static s => s.Description).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}, as the current API names them.",
                [.. rewriter.Renamed.Select(static s => s.Location.Evidence(s.Symbol)).Distinct()]
            )
        );
    }

    /// <summary>
    /// Renames the previews' renamed types and members: <c>ServiceTaskResult.Success</c> is <c>EndTask</c>,
    /// <c>ServiceTaskMailbox</c> is <c>ReplyAddress</c>, the reply forwarder says reply address where it said
    /// mailbox, and so on. Doc comment references are renamed with them. A method left as it is is not changed.
    /// </summary>
    private sealed class RenameRewriter(ScannedCSharpFile file, TypeNames names)
        : CSharpSyntaxRewriter(visitIntoStructuredTrivia: true)
    {
        public List<(CSharpLocation Location, string Symbol, string Description)> Renamed { get; } = [];

        /// <summary>
        /// The calls whose return types prevent renaming them.
        /// </summary>
        public List<(
            CSharpLocation Location,
            string Type,
            string Member,
            string Replacement,
            string ReturnType
        )> Left { get; } = [];

        public override SyntaxNode? Visit(SyntaxNode? node) =>
            node?.HasAnnotation(_leftAsItIs) == true ? node : base.Visit(node);

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            if (
                PreviewApi.RenamedTypes.TryGetValue(node.Identifier.ValueText, out var renamed)
                && IsTypeReference(node)
                && names.IsAltinn(node)
            )
            {
                var symbol = node.Identifier.ValueText;
                Renamed.Add((file.At(node), symbol, $"{symbol} is {renamed}"));
                return node.WithIdentifier(SyntaxFactory.Identifier(renamed).WithTriviaFrom(node.Identifier));
            }

            return base.VisitIdentifierName(node);
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            var visited = (MemberAccessExpressionSyntax?)base.VisitMemberAccessExpression(node) ?? node;
            var member = node.Name.Identifier.ValueText;
            foreach (var rename in PreviewApi.RenamedMembers.Where(rename => rename.Member == member))
            {
                var matches = rename.OnInstance
                    ? IsOfAltinnType(node.Expression, rename.Type, names) == true
                    : NamesAltinnType(node.Expression, rename.Type, names);
                if (!matches)
                {
                    continue;
                }

                if (
                    rename.Returned is { } returned
                    && node.Parent is InvocationExpressionSyntax call
                    && call.Expression == node
                    && call.HasAnnotation(_heldAsReturned)
                )
                {
                    Left.Add((file.At(call), rename.Type, rename.Member, rename.Renamed, returned));
                    return visited;
                }

                var symbol = $"{rename.Type}.{rename.Member}";
                Renamed.Add((file.At(node), symbol, $"{symbol} is {rename.Renamed}"));
                return visited.WithName(SyntaxFactory.IdentifierName(rename.Renamed).WithTriviaFrom(visited.Name));
            }

            return visited;
        }

        public override SyntaxNode? VisitQualifiedCref(QualifiedCrefSyntax node)
        {
            var visited = (QualifiedCrefSyntax?)base.VisitQualifiedCref(node) ?? node;
            if (node.Member is not NameMemberCrefSyntax { Name: IdentifierNameSyntax member })
            {
                return visited;
            }

            foreach (var (type, from, to, _, _) in PreviewApi.RenamedMembers)
            {
                if (member.Identifier.ValueText == from && NamesAltinnType(node.Container, type, names))
                {
                    var symbol = $"{type}.{from}";
                    Renamed.Add((file.At(node), symbol, $"{symbol} is {to}"));
                    return visited.WithMember(
                        SyntaxFactory.NameMemberCref(SyntaxFactory.IdentifierName(to)).WithTriviaFrom(visited.Member)
                    );
                }
            }

            return visited;
        }

        public override SyntaxNode? VisitArgument(ArgumentSyntax node)
        {
            var visited = (ArgumentSyntax?)base.VisitArgument(node) ?? node;
            if (
                node is { NameColon: { } nameColon, Parent.Parent: { } call }
                && PreviewApi.RenamedParameters.FirstOrDefault(rename =>
                    rename.Parameter == nameColon.Name.Identifier.ValueText && Calls(call, rename, names) == true
                )
                    is { } renamed
            )
            {
                Renamed.Add(
                    (
                        file.At(node),
                        $"{renamed.Type}.{renamed.Method}",
                        $"{renamed.Method}'s {renamed.Parameter} is {renamed.Renamed}"
                    )
                );
                return visited.WithNameColon(
                    nameColon.WithName(SyntaxFactory.IdentifierName(renamed.Renamed).WithTriviaFrom(nameColon.Name))
                );
            }

            return visited;
        }

        public override SyntaxNode? VisitSubpattern(SubpatternSyntax node)
        {
            var visited = (SubpatternSyntax?)base.VisitSubpattern(node) ?? node;
            if (
                node.NameColon is { } nameColon
                && PreviewApi.RenamedMembers.FirstOrDefault(rename =>
                    rename.OnInstance
                    && rename.Member == nameColon.Name.Identifier.ValueText
                    && Matches(node, rename.Type, names) == true
                )
                    is { } renamed
            )
            {
                var symbol = $"{renamed.Type}.{renamed.Member}";
                Renamed.Add((file.At(node), symbol, $"{symbol} is {renamed.Renamed}"));
                return visited.WithNameColon(
                    nameColon.WithName(SyntaxFactory.IdentifierName(renamed.Renamed).WithTriviaFrom(nameColon.Name))
                );
            }

            return visited;
        }
    }

    /// <summary>
    /// Whether the call is to the method or constructor whose parameter <paramref name="rename"/> renames: by the type
    /// the call creates or its receiver is declared with. A call without a receiver is to the app's own method.
    /// <c>null</c> when the upgrade cannot tell.
    /// </summary>
    private static bool? Calls(SyntaxNode call, ParameterRename rename, TypeNames names)
    {
        if (call is ObjectCreationExpressionSyntax creation)
        {
            return rename.Method == rename.Type && NamesAltinnType(creation.Type, rename.Type, names);
        }

        if (call is not InvocationExpressionSyntax invocation)
        {
            return false;
        }

        var receiver = DeclaredTypeReceiverClassifier.ReceiverOf(invocation, out var name);
        if ((name ?? invocation.Expression as SimpleNameSyntax)?.Identifier.ValueText != rename.Method)
        {
            return false;
        }

        return receiver is null ? false : IsOfAltinnType(receiver, rename.Type, names);
    }

    /// <summary>
    /// Whether a property pattern's member is one of the type <paramref name="typeName"/>: by the type the pattern names
    /// or the type of what it matches. <c>null</c> when the upgrade cannot tell.
    /// </summary>
    private static bool? Matches(SubpatternSyntax subpattern, string typeName, TypeNames names)
    {
        if (subpattern is not { NameColon: not null, Parent.Parent: RecursivePatternSyntax pattern })
        {
            return null;
        }

        if (pattern.Type is { } type)
        {
            return NamesAltinnType(type, typeName, names);
        }

        return PatternInput(pattern) is { } input ? IsOfAltinnType(input, typeName, names) : null;
    }

    /// <summary>
    /// What a pattern matches: the operand of <c>is</c>, or what a <c>switch</c> switches on, through <c>and</c>,
    /// <c>or</c>, <c>not</c> and parentheses.
    /// </summary>
    private static ExpressionSyntax? PatternInput(PatternSyntax pattern)
    {
        SyntaxNode node = pattern;
        while (node.Parent is BinaryPatternSyntax or UnaryPatternSyntax or ParenthesizedPatternSyntax)
        {
            node = node.Parent;
        }

        return node.Parent switch
        {
            IsPatternExpressionSyntax match => match.Expression,
            SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax switchExpression } =>
                switchExpression.GoverningExpression,
            CasePatternSwitchLabelSyntax { Parent.Parent: SwitchStatementSyntax switchStatement } =>
                switchStatement.Expression,
            _ => null,
        };
    }

    /// <summary>
    /// Whether the expression is of the Altinn type <paramref name="typeName"/>: by the type its name is declared with.
    /// <c>this</c> and <c>base</c> are the app's own. <c>null</c> when the upgrade cannot tell, as for what a call
    /// returns or a name declared with <c>var</c>.
    /// </summary>
    private static bool? IsOfAltinnType(ExpressionSyntax expression, string typeName, TypeNames names)
    {
        IdentifierNameSyntax name;
        switch (Unwrap(expression))
        {
            case ThisExpressionSyntax or BaseExpressionSyntax:
                return false;
            case IdentifierNameSyntax identifier:
                name = identifier;
                break;
            case MemberAccessExpressionSyntax
            {
                Expression: ThisExpressionSyntax,
                Name: IdentifierNameSyntax identifier
            }:
                name = identifier;
                break;
            default:
                return null;
        }

        if (DeclaredTypes(name) is not { } declared || declared.Any(static type => type is null || type.IsVar))
        {
            return null;
        }

        var altinn = declared
            .OfType<TypeSyntax>()
            .Select(type => NamesAltinnType(Unnullable(type), typeName, names))
            .Distinct()
            .ToList();
        return altinn is [var single] ? single : null;
    }

    private static TypeSyntax Unnullable(TypeSyntax type) =>
        type is NullableTypeSyntax nullable ? nullable.ElementType : type;

    /// <summary>
    /// The types the nearest declarations of the name give it, each <c>null</c> where it is declared without one: the
    /// parameters, locals, catch clauses and patterns of the innermost function or block that declares it, or else
    /// the fields, properties and primary constructor parameters of its type. <c>null</c> when nothing declares it.
    /// </summary>
    private static List<TypeSyntax?>? DeclaredTypes(IdentifierNameSyntax name)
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
            {
                return declared;
            }

            if (scope is TypeDeclarationSyntax)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the node declares <paramref name="name"/>, and the type it gives it.
    /// </summary>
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

    /// <summary>
    /// Whether the call's result is held or used as <paramref name="typeName"/>, the type the previews' member
    /// returned: when it initializes or is assigned to a <c>var</c> local or one of that type, is read from, infers
    /// <c>FromResult</c>'s type argument, or is returned from a method that names the type in its return type.
    /// </summary>
    private static bool IsHeldAs(InvocationExpressionSyntax call, string typeName)
    {
        ExpressionSyntax direct = call;
        while (direct.Parent is ParenthesizedExpressionSyntax parenthesized)
        {
            direct = parenthesized;
        }

        // What the value goes into, through parentheses and the branches of a conditional or switch.
        ExpressionSyntax value = direct;
        while (
            value.Parent switch
            {
                ParenthesizedExpressionSyntax parenthesized => (ExpressionSyntax)parenthesized,
                ConditionalExpressionSyntax conditional when conditional.Condition != value => conditional,
                SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax switchExpression } arm
                    when arm.Expression == value => switchExpression,
                _ => null,
            }
                is { } outer
        )
        {
            value = outer;
        }

        bool Names(TypeSyntax? type) =>
            type is null
            || type.IsVar
            || type.DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Any(n => n.Identifier.ValueText == typeName);

        return value.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Expression == value,
            ConditionalAccessExpressionSyntax access => access.Expression == value,
            EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration }
            } => Names(declaration.Type),
            EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => Names(property.Type),
            AssignmentExpressionSyntax { Left: IdentifierNameSyntax target } assignment
                when assignment.Right == value => DeclaredTypes(target)?.Any(Names) == true,
            ArgumentSyntax
            {
                Parent.Parent: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name: IdentifierNameSyntax { Identifier.ValueText: "FromResult" }
                    },
                },
            } => value == direct,
            ReturnStatementSyntax or ArrowExpressionClauseSyntax => OwningFunction(value) switch
            {
                MethodDeclarationSyntax method => Names(method.ReturnType),
                LocalFunctionStatementSyntax local => Names(local.ReturnType),
                _ => false,
            },
            _ => false,
        };
    }

    /// <summary>
    /// Doc comment references to the previews' API that the current one lacks become code spans: a builder method
    /// in the current vocabulary, as <c>&lt;see cref="PipelineBuilder.Finally"/&gt;</c> becomes
    /// <c>&lt;c&gt;Stage&lt;/c&gt;</c>, and a removed type as it is written.
    /// </summary>
    private void RewriteDocReferences(ScannedCSharpFile file, TypeNames names, List<UpgradeFinding> findings)
    {
        var replacements = new Dictionary<XmlNodeSyntax, XmlNodeSyntax>();
        var crefs = file
            .Root.DescendantNodes(static node => !node.HasAnnotation(_leftAsItIs), descendIntoTrivia: true)
            .OfType<XmlCrefAttributeSyntax>();
        foreach (var attribute in crefs)
        {
            var text = attribute.Cref switch
            {
                QualifiedCrefSyntax
                {
                    Container: var container,
                    Member: NameMemberCrefSyntax { Name: SimpleNameSyntax member }
                } when PreviewApi.IsBuilderMethod(member.Identifier.ValueText) && IsBuilder(container) =>
                    PreviewApi.RemovedBuilderMethods.GetValueOrDefault(member.Identifier.ValueText)
                        ?? member.Identifier.ValueText,
                var cref
                    when cref.DescendantNodesAndSelf()
                        .OfType<IdentifierNameSyntax>()
                        .Any(identifier =>
                            PreviewApi.RemovedTypes.ContainsKey(identifier.Identifier.ValueText)
                            && names.IsAltinn(identifier)
                        ) => cref.ToString(),
                _ => null,
            };
            if (text is null)
            {
                continue;
            }

            switch (attribute.Parent)
            {
                case XmlEmptyElementSyntax { Name.LocalName.ValueText: "see" or "seealso" } element:
                    replacements[element] = CodeSpan([SyntaxFactory.XmlText(text)]).WithTriviaFrom(element);
                    break;
                case XmlElementStartTagSyntax
                {
                    Name.LocalName.ValueText: "see" or "seealso",
                    Parent: XmlElementSyntax element,
                }:
                    replacements[element] = CodeSpan(element.Content).WithTriviaFrom(element);
                    break;
            }
        }

        if (replacements.Count == 0)
        {
            return;
        }

        _scanner.Update(file, file.Root.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]));
        findings.Add(
            UpgradeFinding.Changed(
                "csharp.rewrite.preview.docReferences",
                $"{file.RelativePath}: doc comments name the previews' pipeline API, which the current one does not have, "
                    + "in code spans instead of references, with Finally as Stage and HandleReplies and ConcludeOnReplies "
                    + "as ExternalStage.",
                [new CSharpLocation(file.RelativePath, 0, 0).Evidence()]
            )
        );
    }

    private static XmlElementSyntax CodeSpan(SyntaxList<XmlNodeSyntax> content) =>
        SyntaxFactory.XmlElement(
            SyntaxFactory.XmlElementStartTag(SyntaxFactory.XmlName("c")),
            content,
            SyntaxFactory.XmlElementEndTag(SyntaxFactory.XmlName("c"))
        );

    /// <summary>
    /// Reports what still names the previews' API with its file and line: a removed type, a renamed or removed type
    /// or a renamed member in code a directive disables, and a renamed member read or parameter named where the
    /// upgrade cannot tell whether it is the App library's. A method reported as a whole is skipped, since its to-do
    /// covers it.
    /// </summary>
    private static void ReportLeftovers(ScannedCSharpFile file, TypeNames names, List<UpgradeFinding> findings)
    {
        var found = new HashSet<(CSharpLocation Location, string Symbol, string Text)>();
        bool Visible(SyntaxNode node) => !node.HasAnnotation(_leftAsItIs);
        var nodes = file.Root.DescendantNodes(Visible).ToList();
        var identifiers = nodes.OfType<IdentifierNameSyntax>().ToList();
        foreach (var identifier in identifiers)
        {
            var name = identifier.Identifier.ValueText;
            if (
                PreviewApi.RemovedTypes.TryGetValue(name, out var replacement)
                && IsTypeReference(identifier)
                && names.IsAltinn(identifier)
            )
            {
                found.Add((file.At(identifier), name, $"{name} was removed. {replacement}."));
            }
            else if (
                PreviewApi.CreatedByFactories.TryGetValue(name, out var instead)
                && IsTypeReference(identifier)
                && !InTypeTest(identifier)
                && names.IsAltinn(identifier)
            )
            {
                found.Add(
                    (
                        file.At(identifier),
                        name,
                        $"if this creates or holds a {name}, it has no public constructor now. {instead}."
                    )
                );
            }
        }

        foreach (
            var disabled in file
                .Root.DescendantTrivia(Visible)
                .Where(static t => t.IsKind(SyntaxKind.DisabledTextTrivia))
        )
        {
            foreach (Match match in PreviewApi.MemberOrType.Matches(disabled.ToString()))
            {
                found.Add(PreviewApi.DisabledReference(file.AtPosition(disabled.SpanStart + match.Index), match.Value));
            }
        }

        bool Named(string typeName) => identifiers.Any(identifier => identifier.Identifier.ValueText == typeName);
        foreach (var rename in PreviewApi.RenamedMembers.Where(static rename => rename.OnInstance))
        {
            if (!Named(rename.Type))
            {
                continue;
            }

            foreach (var node in nodes)
            {
                var reads = node switch
                {
                    MemberAccessExpressionSyntax access when access.Name.Identifier.ValueText == rename.Member =>
                        IsOfAltinnType(access.Expression, rename.Type, names),
                    SubpatternSyntax { NameColon.Name.Identifier.ValueText: var member } subpattern
                        when member == rename.Member => Matches(subpattern, rename.Type, names),
                    _ => false,
                };
                if (reads != false)
                {
                    found.Add(
                        (
                            file.At(node),
                            $"{rename.Type}.{rename.Member}",
                            $"if this reads {rename.Type}.{rename.Member}, it is {rename.Renamed} now."
                        )
                    );
                }
            }
        }

        foreach (var rename in PreviewApi.RenamedParameters)
        {
            if (!Named(rename.Type))
            {
                continue;
            }

            foreach (var argument in nodes.OfType<ArgumentSyntax>())
            {
                if (
                    argument is { NameColon.Name.Identifier.ValueText: var parameter, Parent.Parent: { } call }
                    && parameter == rename.Parameter
                    && Calls(call, rename, names) != false
                )
                {
                    found.Add(
                        (
                            file.At(argument),
                            $"{rename.Type}.{rename.Method}",
                            $"if this calls {rename.Type}.{rename.Method}, its {rename.Parameter}: is {rename.Renamed}: now."
                        )
                    );
                }
            }
        }

        // Keep the existing line and local text ordering at the command boundary.
        foreach (
            var entry in found
                .OrderBy(static item => item.Location.Line)
                .ThenBy(static item => item.Text, StringComparer.CurrentCulture)
        )
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.preview.references",
                    $"{entry.Location.Format()}: {entry.Text}",
                    [entry.Location.Evidence(entry.Symbol)]
                )
            );
        }
    }
}
