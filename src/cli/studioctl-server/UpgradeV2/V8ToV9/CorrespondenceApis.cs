using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves the code of an app to the Correspondence API of v9, where the change is certain. v8 took a sender, a time the
/// notification is sent, a time the system may delete the correspondence and a place an attachment is kept, and sent
/// none of them. v9 does not have them, so they are removed. A notification has a list of custom recipients instead
/// of one. The builder has no step for the sender. A payload takes how it authenticates instead of the Maskinporten
/// enum or a token factory. An attachment takes its data as a stream instead of bytes.
/// </summary>
/// <remarks>
/// <para>
/// With the project the compiler says what a call, a type and an argument are. Without it a builder method is the
/// library's in a chain that starts at a builder type of the library, or at a name declared with one, and a type is
/// the library's where the code imports its namespace and declares no type of that name. Other code is left as it is,
/// and the compiler reports what v9 does not have.
/// </para>
/// <para>
/// Bytes given to <c>WithData</c> are wrapped in a <c>MemoryStream</c>, and a stream is left. A
/// <c>ReadOnlyMemory&lt;byte&gt;</c> cannot be wrapped as it is, and data of a type the upgrade cannot tell would not
/// compile wrapped if it is a stream. A person changes those, and the calls that cannot be removed where they are.
/// </para>
/// </remarks>
internal sealed class CorrespondenceApis : IMigration
{
    private const string Builders = "Altinn.App.Core.Features.Correspondence.Builder";
    private const string Models = "Altinn.App.Core.Features.Correspondence.Models";
    private const string AuthenticationType = "CorrespondenceAuthenticationMethod";
    private const string Authorisation = "CorrespondenceAuthorisation";
    private const string SenderStep = "ICorrespondenceRequestBuilderSender";
    private const string SendersReferenceStep = "ICorrespondenceRequestBuilderSendersReference";
    private const string Notification = "CorrespondenceNotification";
    private const string WithData = "WithData";
    private const string Changed = "csharp.rewrite.replaceCorrespondence";
    private const string Review = "csharp.rewrite.reviewCorrespondence";

    private static readonly HashSet<string> _ignoredMethods = new(StringComparer.Ordinal)
    {
        "WithSender",
        "WithAllowSystemDeleteAfter",
        "WithRequestedSendTime",
        "WithDataLocationType",
    };

    private static readonly Dictionary<string, HashSet<string>> _ignoredProperties = new(StringComparer.Ordinal)
    {
        ["CorrespondenceRequest"] = new(StringComparer.Ordinal) { "Sender", "AllowSystemDeleteAfter" },
        [Notification] = new(StringComparer.Ordinal) { "RequestedSendTime" },
        ["CorrespondenceAttachment"] = new(StringComparer.Ordinal) { "DataLocationType" },
    };

    private static readonly HashSet<string> _payloads = new(StringComparer.Ordinal)
    {
        "SendCorrespondencePayload",
        "GetCorrespondenceStatusPayload",
    };

    public string Id => "csharp.correspondenceApis";
    public string Name => "Correspondence APIs";
    public string CleanMessage => "No removed Correspondence APIs in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(FormsAppFiles.Code);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
            {
                var changes = new Changes(file, new Meaning(file.Semantics, names));
                changes.Find();
                foreach (var finding in changes.Findings)
                    run.Report(finding);
                if (changes.Replaced.Count == 0 && changes.Removed.Count == 0)
                    continue;

                var removed = new SyntaxAnnotation();
                var root = file.Root.ReplaceNodes(
                    changes.Replaced.Keys.Concat(changes.Removed),
                    (original, rewritten) =>
                        changes.Replaced.TryGetValue(original, out var replace)
                            ? replace(rewritten)
                            : rewritten.WithAdditionalAnnotations(removed)
                );
                file.Replace(
                    root.RemoveNodes(root.GetAnnotatedNodes(removed), SyntaxRemoveOptions.KeepNoTrivia) ?? root
                );
            }
        });
    }

    /// <summary>What the changes to a file are, found on the tree it was opened with.</summary>
    private sealed class Changes(CSharpFile file, Meaning meaning)
    {
        public Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>> Replaced { get; } = [];
        public List<SyntaxNode> Removed { get; } = [];
        public List<Finding> Findings { get; } = [];

        public void Find()
        {
            foreach (var node in file.Root.DescendantNodes())
            {
                switch (node)
                {
                    case InvocationExpressionSyntax call:
                        Call(call);
                        break;
                    case BaseObjectCreationExpressionSyntax creation:
                        Creation(creation);
                        break;
                    case IdentifierNameSyntax { Identifier.Text: SenderStep } name when meaning.IsSenderStep(name):
                        Replaced[name] = _ => SyntaxFactory.IdentifierName(SendersReferenceStep).WithTriviaFrom(name);
                        Findings.Add(
                            Finding.Changed(
                                Changed,
                                $"Replaced {SenderStep} with {SendersReferenceStep} in {file.Path}. v9 has no step "
                                    + "for the sender.",
                                [Evidence(name, SenderStep)]
                            )
                        );
                        break;
                }
            }
        }

        private void Call(InvocationExpressionSyntax call)
        {
            if (AppLibrary.Call(call) is not var (receiver, method))
                return;
            string name = method.Identifier.Text;
            if (name == WithData && call.ArgumentList.Arguments is [var data])
                Data(call, method, receiver, data);
            else if (_ignoredMethods.Contains(name) && meaning.IsBuilderCall(call, receiver))
                Ignored(call, method);
        }

        // A call of a method whose argument v8 did not use: the statement it is goes, or the chain goes on without it.
        private void Ignored(InvocationExpressionSyntax call, SimpleNameSyntax method)
        {
            string name = method.Identifier.Text;
            string note = call.ArgumentList.Arguments.Any(argument =>
                argument.Expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any()
            )
                ? " What was given to it is no longer worked out, and that includes a call."
                : "";
            if (
                call.Parent is ExpressionStatementSyntax statement
                && call.Expression is MemberAccessExpressionSyntax { Expression: not InvocationExpressionSyntax }
            )
            {
                Removed.Add(statement);
            }
            else if (call.Expression is MemberAccessExpressionSyntax && CanEndChainBefore(call))
            {
                bool goesOn = call.Parent is MemberAccessExpressionSyntax;
                Replaced[call] = rewritten => Before((InvocationExpressionSyntax)rewritten, goesOn);
            }
            else
            {
                Findings.Add(
                    Finding.Manual(
                        Review,
                        $"{file.Path} calls {name}, which v9 does not have. v8 did not send what it was given. Remove "
                            + "the call.",
                        [Evidence(method, name)]
                    )
                );
                return;
            }
            Findings.Add(
                Finding.Changed(
                    Changed,
                    $"Removed {name}(..) from {file.Path}. v8 did not send what it was given, and v9 does not have "
                        + $"it.{note}",
                    [Evidence(method, name)]
                )
            );
        }

        // What a chain is without its last call. Where the chain goes on on the next line, the line ends as the
        // receiver's did, so a comment on the line of the call goes with it. Otherwise it ends as the call did.
        private static ExpressionSyntax Before(InvocationExpressionSyntax call, bool goesOn)
        {
            var receiver = ((MemberAccessExpressionSyntax)call.Expression).Expression;
            var trailing =
                goesOn && receiver.GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia)
                    ? receiver.GetTrailingTrivia()
                    : call.GetTrailingTrivia();
            return receiver.WithLeadingTrivia(call.GetLeadingTrivia()).WithTrailingTrivia(trailing);
        }

        // Where the receiver can stand in place of the call: a chain that goes on, a value that is used, or a
        // statement whose receiver is itself a call.
        private static bool CanEndChainBefore(InvocationExpressionSyntax call) =>
            call.Parent switch
            {
                MemberAccessExpressionSyntax access => access.Expression == call,
                EqualsValueClauseSyntax or ReturnStatementSyntax or ArgumentSyntax => true,
                AssignmentExpressionSyntax assignment => assignment.Right == call,
                ExpressionStatementSyntax => call.Expression
                    is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax },
                _ => false,
            };

        private void Data(
            InvocationExpressionSyntax call,
            SimpleNameSyntax method,
            ExpressionSyntax receiver,
            ArgumentSyntax data
        )
        {
            switch (meaning.Data(call, receiver, data.Expression))
            {
                case Payload.Bytes:
                    var stream = meaning.TypeAt(call, typeof(MemoryStream).Namespace ?? "", nameof(MemoryStream));
                    Replaced[data] = rewritten =>
                    {
                        var argument = (ArgumentSyntax)rewritten;
                        return argument.WithExpression(
                            SyntaxFactory
                                .ObjectCreationExpression(
                                    SyntaxFactory.Token(SyntaxKind.NewKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                                    stream,
                                    SyntaxFactory.ArgumentList(
                                        SyntaxFactory.SingletonSeparatedList(
                                            SyntaxFactory.Argument(argument.Expression.WithoutTrivia())
                                        )
                                    ),
                                    null
                                )
                                .WithTriviaFrom(argument.Expression)
                        );
                    };
                    Findings.Add(
                        Finding.Changed(
                            Changed,
                            $"Wrapped the bytes given to WithData in {file.Path} in a MemoryStream. v9 takes a stream.",
                            [Evidence(method, WithData)]
                        )
                    );
                    break;
                case Payload.Memory:
                    Findings.Add(
                        Finding.Manual(
                            Review,
                            $"{file.Path} gives WithData {data.Expression}, a ReadOnlyMemory<byte>, and v9 takes a "
                                + "stream. Give it a stream, or new MemoryStream(data.ToArray()), which copies the data.",
                            [Evidence(method, WithData)]
                        )
                    );
                    break;
                case Payload.Unknown:
                    Findings.Add(
                        Finding.Manual(
                            Review,
                            $"{file.Path} gives WithData {data.Expression}, and v9 takes a stream instead of bytes. "
                                + "The upgrade cannot tell which it is. If it is bytes, wrap it in new MemoryStream(..).",
                            [Evidence(method, WithData)]
                        )
                    );
                    break;
            }
        }

        private void Creation(BaseObjectCreationExpressionSyntax creation)
        {
            if (meaning.CreatedType(creation) is not { } type)
                return;
            var arguments = new Dictionary<int, Func<ExpressionSyntax, ExpressionSyntax>>();
            if (
                _payloads.Contains(type)
                && creation.ArgumentList?.Arguments is [_, var authentication, ..]
                && Authenticated(creation, authentication.Expression) is { } replaced
            )
                arguments[1] = replaced;

            var removed = new HashSet<int>();
            int recipient = -1;
            var assignments = creation.Initializer?.Expressions ?? default;
            _ignoredProperties.TryGetValue(type, out var ignored);
            for (int index = 0; index < assignments.Count; index++)
            {
                if (assignments[index] is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax property })
                    continue;
                string name = property.Identifier.Text;
                if (ignored?.Contains(name) == true)
                {
                    removed.Add(index);
                    Findings.Add(
                        Finding.Changed(
                            Changed,
                            $"Removed {type}.{name} from {file.Path}. v8 did not send it, and v9 does not have it.",
                            [Evidence(assignments[index], $"{type}.{name}")]
                        )
                    );
                }
                else if (type == Notification && name == "CustomRecipient")
                {
                    recipient = index;
                    Findings.Add(
                        Finding.Changed(
                            Changed,
                            $"Replaced CustomRecipient with the list CustomRecipients in {file.Path}, which is what v9 "
                                + "has.",
                            [Evidence(assignments[index], "CustomRecipient")]
                        )
                    );
                }
            }
            if (arguments.Count == 0 && removed.Count == 0 && recipient < 0)
                return;

            Replaced[creation] = rewritten =>
            {
                var result = (BaseObjectCreationExpressionSyntax)rewritten;
                if (result.ArgumentList is { } list)
                {
                    foreach (var (index, replace) in arguments)
                    {
                        var argument = list.Arguments[index];
                        list = list.WithArguments(
                            list.Arguments.Replace(
                                argument,
                                argument.WithExpression(
                                    replace(argument.Expression).WithTriviaFrom(argument.Expression)
                                )
                            )
                        );
                    }
                    result = result.WithArgumentList(list);
                }
                if (result.Initializer is not { } initializer)
                    return result;
                var expressions = initializer.Expressions;
                if (recipient >= 0 && expressions[recipient] is AssignmentExpressionSyntax assignment)
                {
                    expressions = expressions.Replace(
                        assignment,
                        assignment
                            .WithLeft(SyntaxFactory.IdentifierName("CustomRecipients").WithTriviaFrom(assignment.Left))
                            .WithRight(
                                SyntaxFactory
                                    .CollectionExpression(
                                        SyntaxFactory.SingletonSeparatedList<CollectionElementSyntax>(
                                            SyntaxFactory.ExpressionElement(assignment.Right.WithoutTrivia())
                                        )
                                    )
                                    .WithTriviaFrom(assignment.Right)
                            )
                    );
                }
                initializer = initializer.WithExpressions(expressions);
                // Removed together, so that the commas and the lines between them go with them.
                initializer =
                    initializer.RemoveNodes(
                        removed.Select(index => initializer.Expressions[index]),
                        SyntaxRemoveOptions.KeepNoTrivia
                    ) ?? initializer;
                if (initializer.Expressions.Count > 0)
                    return result.WithInitializer(initializer);
                return Without(result);
            };
        }

        // A creation without its initializer, which ends as the initializer did. A type needs parentheses then.
        private static BaseObjectCreationExpressionSyntax Without(BaseObjectCreationExpressionSyntax creation)
        {
            var end = creation.Initializer?.GetTrailingTrivia() ?? default;
            var list = creation.ArgumentList is { } arguments
                ? arguments.WithoutTrailingTrivia()
                : SyntaxFactory.ArgumentList();
            if (creation is ObjectCreationExpressionSyntax { ArgumentList: null } typed)
                creation = typed.WithType(typed.Type.WithoutTrailingTrivia());
            return creation.WithInitializer(null).WithArgumentList(list.WithTrailingTrivia(end));
        }

        // What v9 takes for the authentication a payload was given, or none when it was given something else.
        private Func<ExpressionSyntax, ExpressionSyntax>? Authenticated(SyntaxNode at, ExpressionSyntax given)
        {
            var method = meaning.TypeAt(at, "Altinn.App.Core.Features", AuthenticationType);
            if (given is AnonymousFunctionExpressionSyntax)
            {
                // A function can only be the token factory of v8.
                Findings.Add(
                    Finding.Changed(
                        Changed,
                        $"Gave the token factory in {file.Path} to {AuthenticationType}.Custom, which is what v9 takes.",
                        [Evidence(given, AuthenticationType)]
                    )
                );
                return rewritten => Invoke(method, "Custom", SyntaxFactory.Argument(rewritten.WithoutTrivia()));
            }
            if (!meaning.IsMaskinporten(given))
                return null;
            Findings.Add(
                Finding.Changed(
                    Changed,
                    $"Replaced {Authorisation}.Maskinporten with {AuthenticationType}.Default() in {file.Path}, which is "
                        + "what v9 takes. Default() also asks Maskinporten for altinn:serviceowner/instances.read and "
                        + "altinn:serviceowner/instances.write, so the Maskinporten client of the app needs those scopes.",
                    [Evidence(given, Authorisation)]
                )
            );
            return _ => Invoke(method, "Default");
        }

        private static InvocationExpressionSyntax Invoke(
            TypeSyntax type,
            string method,
            params ArgumentSyntax[] arguments
        ) =>
            SyntaxFactory.InvocationExpression(
                SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    type,
                    SyntaxFactory.IdentifierName(method)
                ),
                SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments))
            );

        private Evidence Evidence(SyntaxNode node, string symbol) =>
            new(file.Path, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, symbol);
    }

    private enum Payload
    {
        Unknown,
        Bytes,
        Stream,
        Memory,
    }

    /// <summary>What the compiler says a name in the file means, or else what the code of the app says.</summary>
    private sealed class Meaning(SemanticModel? semantics, CSharpNames names)
    {
        private const int Depth = 4;

        // A call of a builder of the library.
        public bool IsBuilderCall(InvocationExpressionSyntax call, ExpressionSyntax receiver)
        {
            if (semantics is not null)
            {
                var info = semantics.GetSymbolInfo(call);
                if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol method)
                    return AppLibrary.Declares(method) && InNamespace(method.ContainingType, Builders);
            }
            return IsBuilder(receiver, depth: 0);
        }

        // A chain of calls that starts at a builder of the library, or at a name declared as one. Following a local
        // to what it was given stops, should code give a name itself.
        private bool IsBuilder(ExpressionSyntax receiver, int depth)
        {
            var start = receiver;
            while (true)
            {
                if (start is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access })
                    start = access.Expression;
                else if (start is ParenthesizedExpressionSyntax parenthesized)
                    start = parenthesized.Expression;
                else
                    break;
            }
            if (Simple(start) is not { } name)
                return false;
            if (name.EndsWith("Builder", StringComparison.Ordinal) && names.Refers(start, $"{Builders}.{name}"))
                return true;
            if (depth >= Depth)
                return false;
            var declared = Declared(start);
            var given = Initializers(start);
            return declared.Count > 0
                && declared.All(type =>
                    type is null
                        ? given.Count > 0
                        : Simple(type) is { } typeName && names.Refers(type, $"{Builders}.{typeName}")
                )
                && given.All(value => IsBuilder(value, depth + 1));
        }

        public bool IsSenderStep(IdentifierNameSyntax name)
        {
            if (semantics?.GetSymbolInfo(name).Symbol is { } symbol)
                return symbol is INamedTypeSymbol { Name: SenderStep } type && AppLibrary.Declares(type);
            SyntaxNode written =
                name.Parent is QualifiedNameSyntax qualified && qualified.Right == name ? qualified : name;
            return names.Refers(written, $"{Builders}.{SenderStep}");
        }

        // The name of the Correspondence model a creation creates, such as CorrespondenceRequest.
        public string? CreatedType(BaseObjectCreationExpressionSyntax creation)
        {
            if (semantics?.GetTypeInfo(creation).Type is INamedTypeSymbol { TypeKind: not TypeKind.Error } type)
                return AppLibrary.Declares(type) && InNamespace(type, Models) ? type.Name : null;
            return
                Target(creation) is { } written
                && Simple(written) is { } name
                && (_payloads.Contains(name) || _ignoredProperties.ContainsKey(name))
                && names.Refers(written, $"{Models}.{name}")
                ? name
                : null;
        }

        public bool IsMaskinporten(ExpressionSyntax given)
        {
            if (semantics?.GetSymbolInfo(given).Symbol is IFieldSymbol field)
                return field.ContainingType.Name == Authorisation && AppLibrary.Declares(field);
            return given is MemberAccessExpressionSyntax { Name.Identifier.Text: "Maskinporten", Expression: var type }
                && names.Refers(type, $"{Models}.{Authorisation}");
        }

        // What is given to WithData, when the call is the library's. Data given to any other call is taken for a
        // stream, which the migration leaves.
        public Payload Data(InvocationExpressionSyntax call, ExpressionSyntax receiver, ExpressionSyntax data)
        {
            if (semantics is not null)
            {
                var info = semantics.GetSymbolInfo(call);
                if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol method)
                {
                    if (!AppLibrary.Declares(method) || !InNamespace(method.ContainingType, Builders))
                        return Payload.Stream;
                    if (info.Symbol is not null)
                    {
                        return method.Parameters[^1].Type.Name switch
                        {
                            "ReadOnlyMemory" => semantics.GetTypeInfo(data).Type
                                is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
                                ? Payload.Bytes
                                : Payload.Memory,
                            _ => Payload.Stream,
                        };
                    }
                }
                else if (!IsBuilder(receiver, depth: 0))
                {
                    return Payload.Stream;
                }
            }
            else if (!IsBuilder(receiver, depth: 0))
            {
                return Payload.Stream;
            }
            return Written(data, depth: 0);
        }

        // What the code says an expression is.
        private Payload Written(ExpressionSyntax data, int depth)
        {
            if (depth > Depth)
                return Payload.Unknown;
            switch (data)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return Written(parenthesized.Expression, depth + 1);
                case AwaitExpressionSyntax awaited:
                    return Written(awaited.Expression, depth + 1);
                case ObjectCreationExpressionSyntax created:
                    return Of(created.Type);
                case ArrayCreationExpressionSyntax array:
                    return Of(array.Type);
                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.Text: "ToArray",
                        Expression: LiteralExpressionSyntax literal
                    },
                } when literal.IsKind(SyntaxKind.Utf8StringLiteralExpression):
                    return Payload.Bytes;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }:
                    return Returned(access);
                case IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }:
                    var declared = Declared(data);
                    var kinds = declared
                        .OfType<TypeSyntax>()
                        .Select(Of)
                        .Concat(Initializers(data).Select(value => Written(value, depth + 1)))
                        .Distinct()
                        .ToList();
                    return declared.Count > 0 && kinds is [var kind] ? kind : Payload.Unknown;
                default:
                    return Payload.Unknown;
            }
        }

        // What a method of the framework or the library that gives bytes or a stream gives.
        private Payload Returned(MemberAccessExpressionSyntax access)
        {
            var on = access.Expression;
            return access.Name.Identifier.Text switch
            {
                "FromBase64String" when names.Refers(on, "System.Convert") => Payload.Bytes,
                "GetBytes"
                    when on is MemberAccessExpressionSyntax { Expression: var encoding }
                        && names.Refers(encoding, "System.Text.Encoding") => Payload.Bytes,
                "GetDataBytes" when IsDataClient(on) => Payload.Bytes,
                "GetBinaryData" when IsDataClient(on) => Payload.Stream,
                _ => Payload.Unknown,
            };
        }

        private bool IsDataClient(ExpressionSyntax client) =>
            Declared(client) is { Count: > 0 } declared
            && declared.All(type =>
                type is not null && names.Refers(type, "Altinn.App.Core.Internal.Data.IDataClient")
            );

        private static Payload Of(TypeSyntax type) =>
            type switch
            {
                NullableTypeSyntax nullable => Of(nullable.ElementType),
                ArrayTypeSyntax
                {
                    ElementType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.ByteKeyword },
                    RankSpecifiers: [{ Rank: 1 }],
                } => Payload.Bytes,
                GenericNameSyntax
                {
                    Identifier.Text: "ReadOnlyMemory" or "Memory",
                    TypeArgumentList.Arguments: [PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.ByteKeyword }],
                } => Payload.Memory,
                _ when Simple(type)?.EndsWith("Stream", StringComparison.Ordinal) == true => Payload.Stream,
                _ => Payload.Unknown,
            };

        // The types a name is declared with where it is used. A declaration without a type gives null.
        private static List<TypeSyntax?> Declared(ExpressionSyntax name) =>
            name switch
            {
                IdentifierNameSyntax identifier => CSharpNames.Declarations(
                    identifier,
                    identifier.Identifier.Text,
                    inMember: true
                ),
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var member } =>
                    CSharpNames.Declarations(member, member.Identifier.Text, inMember: false),
                _ => [],
            };

        // What the locals of the name that are declared with var are given, in the member the name is used in.
        private static List<ExpressionSyntax> Initializers(ExpressionSyntax name) =>
            name is IdentifierNameSyntax identifier
            && name.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() is { } member
                ?
                [
                    .. member
                        .DescendantNodes()
                        .OfType<VariableDeclaratorSyntax>()
                        .Where(variable =>
                            variable.Identifier.Text == identifier.Identifier.Text
                            && variable.Parent is VariableDeclarationSyntax { Type.IsVar: true }
                        )
                        .Select(variable => variable.Initializer?.Value)
                        .OfType<ExpressionSyntax>(),
                ]
                : [];

        // The name of a type where it is written, without its namespace when the code there has it at hand.
        public TypeSyntax TypeAt(SyntaxNode at, string @namespace, string name)
        {
            bool atHand = semantics is not null
                ? semantics.LookupNamespacesAndTypes(at.SpanStart, name: name) is [INamedTypeSymbol type]
                    && type.ContainingNamespace.ToDisplayString() == @namespace
                : !names.Declares(name) && names.Imports(at, @namespace);
            return atHand
                ? SyntaxFactory.IdentifierName(name)
                : SyntaxFactory.ParseName($"global::{@namespace}.{name}");
        }

        private static bool InNamespace(ISymbol symbol, string @namespace) =>
            symbol.ContainingNamespace?.ToDisplayString() == @namespace;

        // The type new(..) takes from where it is written: its own, that of the variable or property it is given to, or
        // that of the member that returns it.
        private static TypeSyntax? Target(BaseObjectCreationExpressionSyntax creation) =>
            creation switch
            {
                ObjectCreationExpressionSyntax { Type: var type } => type,
                _ => creation.Parent switch
                {
                    EqualsValueClauseSyntax
                    {
                        Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration },
                    } => declaration.Type,
                    EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Type,
                    ReturnStatementSyntax or ArrowExpressionClauseSyntax => creation
                        .Ancestors()
                        .FirstOrDefault(node =>
                            node
                                is AnonymousFunctionExpressionSyntax
                                    or LocalFunctionStatementSyntax
                                    or AccessorDeclarationSyntax
                                    or MemberDeclarationSyntax
                        ) switch
                    {
                        MethodDeclarationSyntax method => method.ReturnType,
                        LocalFunctionStatementSyntax function => function.ReturnType,
                        PropertyDeclarationSyntax property => property.Type,
                        _ => null,
                    },
                    _ => null,
                },
            };

        private static string? Simple(SyntaxNode node) =>
            node switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.Text,
                GenericNameSyntax generic => generic.Identifier.Text,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
                MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
                NullableTypeSyntax nullable => Simple(nullable.ElementType),
                _ => null,
            };
    }
}
