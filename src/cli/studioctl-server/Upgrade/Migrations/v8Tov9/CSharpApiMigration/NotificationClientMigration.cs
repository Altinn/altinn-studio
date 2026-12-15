using System.Text;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Moves notification orders from the obsolete <c>IEmailNotificationClient</c> and <c>ISmsNotificationClient</c>
/// to <c>INotificationOrderClient</c>. The old clients call <c>POST /orders/email</c> and <c>POST /orders/sms</c>,
/// which Altinn Notifications is removing; the new client calls <c>POST /future/orders</c>.
/// </summary>
/// <remarks>
/// <para>
/// A survey of the production apps that called the old endpoints (2026-12-08) found one dominant shape, copied
/// from the documentation: the order is a local built with an object initializer in the same method, it has one
/// recipient written out in the initializer, and the result is only logged. That shape translates one to one
/// into a <c>NotificationOrderRequest</c>, and <c>INotificationOrderClient.Order</c> takes the same arguments as
/// the old <c>Order</c>, so the call itself stays as it is.
/// </para>
/// <para>
/// A file is rewritten only when every order in it has that shape, because rewriting it also changes the type
/// of the injected clients. Any other file is left unchanged and reported as a to-do with the reason, as is
/// every reference to the old clients or their exceptions that is still there afterwards: a <c>catch</c> for
/// <c>EmailNotificationException</c> elsewhere would otherwise stop seeing failures without anyone noticing.
/// </para>
/// <para>
/// Each request gets a new <c>IdempotencyId</c>, so every call sends, as the old clients did. The v8 hooks that
/// order are ported to v9 by hand, and there the hook's <c>context.StepId</c> makes a retried hook send only once.
/// </para>
/// </remarks>
internal sealed class NotificationClientMigration
{
    internal const string EmailClient = "IEmailNotificationClient";
    internal const string SmsClient = "ISmsNotificationClient";
    internal const string NewClient = "INotificationOrderClient";
    private const string EmailException = "EmailNotificationException";
    private const string SmsException = "SmsNotificationException";
    internal const string NewException = "NotificationOrderException";
    private const string FutureNamespace = "Altinn.App.Core.Models.Notifications.Future";

    private static readonly IReadOnlySet<string> NewClientName = new HashSet<string>(StringComparer.Ordinal)
    {
        NewClient,
    };

    /// <summary>
    /// The old API's types, reported wherever they are still referenced after the rewrite.
    /// </summary>
    internal static readonly IReadOnlySet<string> ObsoleteNames = new HashSet<string>(StringComparer.Ordinal)
    {
        EmailClient,
        SmsClient,
        EmailException,
        SmsException,
        "EmailNotification",
        "EmailRecipient",
        "EmailOrderResponse",
        "SmsNotification",
        "SmsRecipient",
        "SmsOrderResponse",
    };

    /// <summary>
    /// The namespaces of the old models. v9 has no types in them, so importing either does not compile.
    /// </summary>
    private static readonly IReadOnlySet<string> ObsoleteNamespaces = new HashSet<string>(StringComparer.Ordinal)
    {
        "Altinn.App.Core.Models.Notifications.Email",
        "Altinn.App.Core.Models.Notifications.Sms",
    };

    private readonly CSharpSourceScanner _scanner;

    public NotificationClientMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate()
    {
        var rewrites = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var unresolved = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var messageChecks = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var channelChecks = new List<(CSharpLocation Location, string Symbol, string Message)>();
        var unresolvedFiles = new HashSet<string>(StringComparer.Ordinal);

        // A catch for one channel's exception may sit far from the other channel's orders, even in another
        // file, so whether the app orders through both channels is decided for the app as a whole. An app that
        // already uses the new client may order either channel through it.
        var appOrdersBothChannels =
            _scanner.Files.SelectMany(static file => FilePlan.ClientChannels(file.Root)).Distinct().Count() > 1
            || _scanner.Files.Any(static file => CSharpSyntaxQueries.TypeReferences(file, NewClientName).Any());

        // Snapshot: Update replaces list entries, which would invalidate a live enumerator.
        foreach (var file in _scanner.Files.ToArray())
        {
            var plan = FilePlan.Create(file, appOrdersBothChannels);
            if (plan is null)
            {
                continue;
            }

            if (plan.Unresolved.Count > 0)
            {
                unresolved.AddRange(plan.Unresolved);
                unresolvedFiles.Add(file.RelativePath);
                continue;
            }

            _scanner.Update(file, plan.Apply());
            rewrites.AddRange(plan.Rewrites);
            messageChecks.AddRange(plan.MessageChecks);
            channelChecks.AddRange(plan.ChannelChecks);
        }

        var leftovers = _scanner
            .Files.Where(file => !unresolvedFiles.Contains(file.RelativePath))
            .SelectMany(file =>
                CSharpSyntaxQueries
                    .TypesImplementing(file, ObsoleteNames)
                    .Concat(CSharpSyntaxQueries.TypeReferences(file, ObsoleteNames))
                    .Concat(ObsoleteNamespaceImports(file))
            )
            .Distinct()
            .OrderBy(static match => match.RelativePath, StringComparer.Ordinal)
            .ThenBy(static match => match.Line)
            .Select(static match => (match.Site, match.Symbol, $"{match.Site.Format()}: {match.Symbol}"))
            .ToList();

        var findings = new List<UpgradeFinding>();
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.notifications.moveOrders",
            $"Moved email and SMS notifications from {EmailClient} and {SmsClient} to {NewClient}, which uses "
                + "POST /future/orders. Each order gets a new IdempotencyId, so every call sends, as before. When "
                + "you move the code to a v9 hook, use the hook's context.StepId instead, so a retried hook "
                + "sends only once. Each order asks to be sent a minute after the call, because Altinn "
                + "Notifications refuses a send time that has passed. Rewrites:",
            rewrites
        );
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.notifications.portOrders",
            $"These files still order notifications through {EmailClient} or {SmsClient}, which v9 does not "
                + "have, so they do not compile. They are left unchanged. Move every order in them to "
                + $"{NewClient}, with one NotificationOrderRequest per recipient: "
                + V9MigrationDocs.Notifications,
            unresolved,
            manual: true
        );

        // Both channel-specific exceptions become NotificationOrderException. The rewritten catch alone
        // cannot tell us which channel it used to handle, or whether it ever relied on the old message.
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.notifications.checkMessage",
            $"These catch blocks now catch {NewException}. They test the exception's message or filter on it, "
                + "and the message has a different format (for example StatusCode=404 instead of NotFound). "
                + "Check that the condition still matches:",
            messageChecks,
            manual: true
        );
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.notifications.checkChannels",
            $"These catch blocks now catch {NewException}, which email and SMS orders both throw. In v8 each "
                + "caught only one channel's failures. Check that each should catch both:",
            channelChecks,
            manual: true
        );
        CSharpLocation.AddGroup(
            findings,
            "csharp.rewrite.notifications.removeReferences",
            "These references to the old notification clients, their models or their exceptions remain. v9 "
                + $"does not have these types or their namespaces, so the code does not compile. Remove them; "
                + $"{NewClient} throws {NewException}:",
            leftovers,
            manual: true
        );

        return new MigrationResult(findings: findings);
    }

    /// <summary>
    /// The using directives, global and alias ones included, that import an old model namespace.
    /// </summary>
    private static IEnumerable<CSharpApiMatch> ObsoleteNamespaceImports(ScannedCSharpFile file) =>
        file
            .Root.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .Where(ImportsObsoleteNamespace)
            .Select(directive => new CSharpApiMatch(file, directive, $"using {directive.Name}"));

    private static bool ImportsObsoleteNamespace(UsingDirectiveSyntax directive) =>
        ImportedNamespaces(directive).Any(ObsoleteNamespaces.Contains);

    /// <summary>
    /// The namespaces a using directive may import. Inside a namespace block, the name may be relative to that
    /// namespace or any around it: <c>using Core.Models.Notifications.Email;</c> in <c>Altinn.App</c>.
    /// </summary>
    private static IEnumerable<string> ImportedNamespaces(UsingDirectiveSyntax directive)
    {
        if (directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) || directive.Name is not { } name)
        {
            yield break;
        }

        var imported = RedundantUsingDirectiveMigration.NormalizedName(name);
        yield return imported;

        var enclosing = string.Join(
            '.',
            directive
                .Ancestors()
                .OfType<BaseNamespaceDeclarationSyntax>()
                .Reverse()
                .Select(static ns => RedundantUsingDirectiveMigration.NormalizedName(ns.Name))
        );
        while (enclosing.Length > 0)
        {
            yield return $"{enclosing}.{imported}";
            var lastDot = enclosing.LastIndexOf('.');
            enclosing = lastDot < 0 ? "" : enclosing[..lastDot];
        }
    }

    private enum Channel
    {
        Email,
        Sms,
    }

    /// <summary>
    /// Everything one file needs: the replacements, or why the file cannot be rewritten.
    /// </summary>
    private sealed class FilePlan
    {
        private readonly ScannedCSharpFile _file;
        private readonly Dictionary<string, Channel> _clientMembers;
        private readonly Dictionary<SyntaxNode, SyntaxNode> _replacements = [];
        private readonly HashSet<SyntaxNode> _accountedMemberReferences = [];
        private readonly Dictionary<string, HashSet<Channel>> _rewrittenMethods = new(StringComparer.Ordinal);
        private readonly HashSet<TryStatementSyntax> _plannedTries = [];
        private readonly List<(InvocationExpressionSyntax Call, SyntaxNode Scope, Channel Channel)> _rewrittenCalls =
        [];
        private readonly Dictionary<SyntaxNode, (Request Request, string Indentation)> _requests = [];
        private readonly List<(CatchClauseSyntax Node, string Exception)> _messageChecks = [];
        private readonly List<(CatchClauseSyntax Node, string Exception)> _channelChecks = [];
        private readonly bool _appOrdersBothChannels;
        private readonly string _newLine;
        private readonly bool _systemInScope;

        private FilePlan(ScannedCSharpFile file, Dictionary<string, Channel> clientMembers, bool appOrdersBothChannels)
        {
            _file = file;
            _clientMembers = clientMembers;
            _appOrdersBothChannels = appOrdersBothChannels;
            _newLine = (file.Document?.Format ?? TextContent.From(file.Root.ToFullString()).Format).NewLine;
            _systemInScope =
                file.Root.Usings.Any(static u => u.Alias is null && u.Name?.ToString() == "System")
                || file.Root.DescendantNodes()
                    .OfType<IdentifierNameSyntax>()
                    .Any(static id =>
                        id.Identifier.Text is "DateTime" or "Guid" or "TimeSpan"
                        && id.Parent is MemberAccessExpressionSyntax access
                        && access.Expression == id
                    );
        }

        public List<(CSharpLocation Location, string Symbol, string Message)> Rewrites { get; } = [];

        public List<(CSharpLocation Location, string Symbol, string Message)> Unresolved { get; } = [];

        public List<(CSharpLocation Location, string Symbol, string Message)> MessageChecks { get; } = [];

        public List<(CSharpLocation Location, string Symbol, string Message)> ChannelChecks { get; } = [];

        /// <summary>
        /// A plan for <paramref name="file"/>, or <c>null</c> when it declares no old client.
        /// </summary>
        public static FilePlan? Create(ScannedCSharpFile file, bool appOrdersBothChannels)
        {
            var members = ClientMembers(file.Root);
            if (members.Count == 0)
            {
                return null;
            }

            var plan = new FilePlan(file, members, appOrdersBothChannels);
            plan.Build();
            return plan;
        }

        public CompilationUnitSyntax Apply()
        {
            // The new orders are written last, so that rewrites planned inside an order's values, such as a read
            // of an earlier order's result, end up in its text.
            foreach (var (creation, (request, indentation)) in _requests)
            {
                _replacements[creation] = SyntaxFactory
                    .ParseExpression(Format(request, indentation))
                    .WithTriviaFrom(creation);
            }

            // Keep each order and catch anchored to both its original source and its new line.
            var tracked = _file.Root.TrackNodes(_replacements.Keys.Concat(ReportedNodes()));
            var replacements = _replacements.ToDictionary(pair => Current(tracked, pair.Key), pair => pair.Value);
            var root = tracked.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]);
            var needsFutureImport =
                _rewrittenCalls.Count > 0
                && !root.DescendantNodes()
                    .OfType<UsingDirectiveSyntax>()
                    .Any(static u => u.Alias is null && ImportedNamespaces(u).Contains(FutureNamespace));

            // v9 has no types in the old model namespaces, so their imports go. The first one becomes the
            // import of the new models when the file needs it, which keeps the directives in their order.
            var firstOldImport = OldImports(root).FirstOrDefault();
            if (needsFutureImport && firstOldImport?.Name is { } oldName)
            {
                var futureImport = firstOldImport.WithName(
                    SyntaxFactory.ParseName(FutureNamespace).WithTriviaFrom(oldName)
                );
                root = root.ReplaceNode(firstOldImport, futureImport);
                needsFutureImport = false;
            }

            var oldImports = OldImports(root);
            if (oldImports.Length > 0)
            {
                root = RedundantUsingDirectiveMigration.Remove(root, oldImports);
            }

            if (needsFutureImport)
            {
                var directive = SyntaxFactory
                    .UsingDirective(SyntaxFactory.ParseName(FutureNamespace))
                    .NormalizeWhitespace()
                    .WithTrailingTrivia(SyntaxFactory.EndOfLine(_newLine));
                // Without other usings, the directive goes first, after the file's header, such as a #define,
                // which must come before any using.
                root =
                    root.Usings.Count > 0
                        ? root.InsertNodesAfter(root.Usings.Last(), [directive])
                        : root.WithoutLeadingTrivia()
                            .WithUsings([directive.WithLeadingTrivia(root.GetLeadingTrivia())]);
            }

            foreach (var (call, _, channel) in _rewrittenCalls)
            {
                var site = SiteIn(root, call);
                var method = OrderMethod(channel);
                Rewrites.Add((site, method, $"{site.Format()}: {method} -> {NewClient}.Order"));
            }
            foreach (var (clause, exception) in _messageChecks)
            {
                var site = SiteIn(root, clause);
                MessageChecks.Add((site, exception, $"{site.Format()}: was catch ({exception})"));
            }
            foreach (var (clause, exception) in _channelChecks)
            {
                var site = SiteIn(root, clause);
                ChannelChecks.Add((site, exception, $"{site.Format()}: was catch ({exception})"));
            }
            return root;
        }

        private static string OrderMethod(Channel channel) =>
            (channel == Channel.Email ? EmailClient : SmsClient) + ".Order";

        private IEnumerable<SyntaxNode> ReportedNodes() =>
            _rewrittenCalls
                .Select(static item => (SyntaxNode)item.Call)
                .Concat(_messageChecks.Select(static item => item.Node))
                .Concat(_channelChecks.Select(static item => item.Node));

        private static SyntaxNode Current(CompilationUnitSyntax root, SyntaxNode original) =>
            root.GetCurrentNode(original)
            ?? throw new InvalidOperationException("The rewrite lost track of a node it changes");

        private CSharpLocation SiteIn(CompilationUnitSyntax root, SyntaxNode original) =>
            _file.At(original) with
            {
                Line = Current(root, original).GetLocation().GetLineSpan().StartLinePosition.Line + 1,
            };

        private static UsingDirectiveSyntax[] OldImports(CompilationUnitSyntax root) =>
            [
                .. root.DescendantNodes()
                    .OfType<UsingDirectiveSyntax>()
                    .Where(static u => u.Alias is null && ImportsObsoleteNamespace(u)),
            ];

        private void Block(SyntaxNode node, string reason, string symbol = "")
        {
            var site = _file.At(node);
            Unresolved.Add((site, symbol, $"{site.Format()}: {reason}"));
        }

        private void Build()
        {
            // The rewrite changes a client's type, and code in other files that orders through a client it can
            // reach would no longer compile, without anything there for this plan to find.
            foreach (var member in ExposedClientMembers(_file.Root))
            {
                Block(member, "other code can reach the client and order through it");
            }

            // The other parts of a partial class can order through its client, in files this plan does not read.
            foreach (var partialType in PartialTypesWithClients(_file.Root))
            {
                Block(partialType, "the class is partial, and its other parts may order", partialType.Identifier.Text);
            }

            var calls = _file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>().ToList();
            foreach (var invocation in calls)
            {
                if (OrderReceiver(invocation) is not var (receiver, channel))
                {
                    continue;
                }

                _accountedMemberReferences.Add(receiver);
                var reason = PlanCall(invocation, channel);
                if (reason is not null)
                {
                    Block(invocation, reason, OrderMethod(channel));
                }
            }

            // Every other use of an injected client must be one this plan understands, because the rewrite
            // changes the client's type: passing it on to other code would no longer compile.
            foreach (var reference in MemberReferences())
            {
                if (_accountedMemberReferences.Contains(reference) || IsClientAssignment(reference))
                {
                    continue;
                }

                Block(reference, $"uses {reference.Identifier.Text} other than to order", reference.Identifier.Text);
            }

            if (Unresolved.Count > 0)
            {
                return;
            }

            foreach (var type in ClientTypeSyntaxes(_file.Root))
            {
                _replacements[type] = RenameType(type, NewClient);
            }

            // Catches are planned once every call is, because a catch must know every order its try block makes.
            foreach (var (call, scope, _) in _rewrittenCalls)
            {
                PlanCatches(call, scope);
            }

            PlanCallerCatches();

            // An order or a catch inside another order's values would be rewritten inside text that is written
            // anew, so the plan could not say where it ended up.
            var creations = _requests.Keys.ToArray();
            foreach (var node in ReportedNodes().Where(node => creations.Any(creation => creation.Contains(node))))
            {
                Block(node, "is inside another order's values");
            }
        }

        private (IdentifierNameSyntax Receiver, Channel Channel)? OrderReceiver(InvocationExpressionSyntax invocation)
        {
            if (
                invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Order" } access
                || ReceiverName(access.Expression) is not { } receiver
                || !_clientMembers.TryGetValue(receiver.Identifier.Text, out var channel)
            )
            {
                return null;
            }

            return (receiver, channel);
        }

        private static IdentifierNameSyntax? ReceiverName(ExpressionSyntax expression) =>
            expression switch
            {
                IdentifierNameSyntax name => name,
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax name } =>
                    name,
                _ => null,
            };

        private IEnumerable<IdentifierNameSyntax> MemberReferences() =>
            _file
                .Root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(id =>
                    _clientMembers.ContainsKey(id.Identifier.Text)
                    && !(
                        id.Parent is MemberAccessExpressionSyntax access
                        && access.Name == id
                        && access.Expression is not ThisExpressionSyntax
                    )
                );

        /// <summary>
        /// A reference that hands a client to another client member, whose type changes with it:
        /// <c>_client = client;</c> in a constructor, a field initialized from a primary constructor parameter,
        /// either one guarded with <c>?? throw</c>, and <c>nameof(client)</c> in that guard.
        /// </summary>
        private bool IsClientAssignment(IdentifierNameSyntax reference)
        {
            var node = reference.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access
                ? access
                : (ExpressionSyntax)reference;
            if (IsNameOfArgument(node))
            {
                return true;
            }

            var value = node;
            if (node.Parent is BinaryExpressionSyntax guard && guard.Left == node && IsClientValue(guard))
            {
                value = guard;
            }

            if (value.Parent is AssignmentExpressionSyntax assignment)
            {
                return assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    && ReceiverName(assignment.Left) is { } left
                    && _clientMembers.ContainsKey(left.Identifier.Text)
                    && IsClientValue(assignment.Right);
            }

            var field = value.Parent?.Parent?.Parent as VariableDeclarationSyntax;
            return value.Parent is EqualsValueClauseSyntax initializer
                && field?.Parent is FieldDeclarationSyntax
                && ChannelOf(field.Type) is not null
                && IsClientValue(initializer.Value);
        }

        /// <summary>
        /// A client member, or one guarded with <c>?? throw</c>.
        /// </summary>
        private bool IsClientValue(ExpressionSyntax expression)
        {
            if (
                expression is BinaryExpressionSyntax guard
                && guard.IsKind(SyntaxKind.CoalesceExpression)
                && guard.Right is ThrowExpressionSyntax
            )
            {
                expression = guard.Left;
            }

            return ReceiverName(expression) is { } name && _clientMembers.ContainsKey(name.Identifier.Text);
        }

        private static bool IsNameOfArgument(ExpressionSyntax node) =>
            node.Parent is ArgumentSyntax argument
            && argument.Parent?.Parent is InvocationExpressionSyntax invocation
            && invocation.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" };

        /// <summary>
        /// Plans one <c>Order</c> call; returns why it cannot be rewritten, or <c>null</c>.
        /// </summary>
        private string? PlanCall(InvocationExpressionSyntax invocation, Channel channel)
        {
            if (invocation.ArgumentList.Arguments.Count != 2)
            {
                return "the call does not pass an order and a cancellation token";
            }

            var scope = invocation
                .Ancestors()
                .FirstOrDefault(static node =>
                    node
                        is BaseMethodDeclarationSyntax
                            or LocalFunctionStatementSyntax
                            or AnonymousFunctionExpressionSyntax
                            or AccessorDeclarationSyntax
                );
            if (scope is null)
            {
                return "the call is not inside a method";
            }

            if (invocation.Parent is not AwaitExpressionSyntax awaitExpression)
            {
                return "the call is not awaited directly";
            }

            VariableDeclaratorSyntax? resultDeclarator = null;
            if (awaitExpression.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator })
            {
                resultDeclarator = declarator;
            }
            else if (awaitExpression.Parent is not ExpressionStatementSyntax)
            {
                return "the result is used in a way the migration does not follow";
            }

            // The new Order names its parameters request and cancellationToken, so named arguments are renamed.
            var labelReplacements = new Dictionary<SyntaxNode, SyntaxNode>();
            foreach (
                var label in invocation
                    .ArgumentList.Arguments.Select(static a => a.NameColon?.Name)
                    .OfType<IdentifierNameSyntax>()
            )
            {
                var newLabel = label.Identifier.Text switch
                {
                    "emailNotification" or "smsNotification" => "request",
                    "ct" or "cancellationToken" => "cancellationToken",
                    _ => null,
                };
                if (newLabel is null)
                {
                    return $"the call names an argument {label.Identifier.Text} the migration does not translate";
                }

                labelReplacements[label] = SyntaxFactory.IdentifierName(newLabel).WithTriviaFrom(label);
            }

            var orderArgument = invocation.ArgumentList.Arguments.FirstOrDefault(static a =>
                a.NameColon is null || a.NameColon.Name.Identifier.Text is "emailNotification" or "smsNotification"
            );
            if (orderArgument is null)
            {
                return "the call does not pass an order and a cancellation token";
            }

            var argument = orderArgument.Expression;
            var creation = argument as BaseObjectCreationExpressionSyntax;
            VariableDeclarationSyntax? orderDeclaration = null;
            if (argument is IdentifierNameSyntax orderName)
            {
                // The nearest declaration in a block around the call: sibling blocks may reuse the name.
                orderDeclaration = scope
                    .DescendantNodes()
                    .OfType<LocalDeclarationStatementSyntax>()
                    .Where(statement =>
                        statement.Declaration.Variables.Count == 1
                        && statement.Declaration.Variables[0].Identifier.Text == orderName.Identifier.Text
                        && statement.SpanStart < invocation.SpanStart
                        && statement.Parent is { } block
                        && block.Span.Contains(invocation.Span)
                    )
                    .Select(static statement => statement.Declaration)
                    .LastOrDefault();
                creation = orderDeclaration?.Variables[0].Initializer?.Value as BaseObjectCreationExpressionSyntax;
                if (creation is null)
                {
                    return "the order is not built with an object initializer in the same method";
                }
            }
            else if (creation is null)
            {
                return "the order is not built with an object initializer in the same method";
            }

            var expectedType = channel == Channel.Email ? "EmailNotification" : "SmsNotification";
            var createdType = creation switch
            {
                ObjectCreationExpressionSyntax explicitCreation => TrailingName(explicitCreation.Type),
                _ when orderDeclaration is { Type.IsVar: false } => TrailingName(orderDeclaration.Type),
                _ => expectedType,
            };
            if (createdType != expectedType)
            {
                return $"the order is {createdType}, not {expectedType}";
            }

            if (creation.ArgumentList is { Arguments.Count: > 0 } || creation.Initializer is not { } initializer)
            {
                return "the order is not built with an object initializer";
            }

            var properties = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            foreach (var expression in initializer.Expressions)
            {
                if (
                    expression is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax property } assignment
                    || !assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                )
                {
                    return "the order's initializer has an entry the migration does not translate";
                }

                properties[property.Identifier.Text] = assignment.Right;
            }

            var request = BuildRequest(channel, properties, out var reason);
            if (request is null)
            {
                return reason;
            }

            // The order local: besides the call, only its recipient's address and its reference may be read.
            var recipientReplacements = new Dictionary<SyntaxNode, SyntaxNode>();
            if (orderDeclaration is not null)
            {
                var name = orderDeclaration.Variables[0].Identifier.Text;
                foreach (var use in IdentifierUses(name, orderDeclaration.Variables[0], scope))
                {
                    if (use == argument)
                    {
                        continue;
                    }

                    if (RecipientAddressAccess(use, channel) is { } access)
                    {
                        recipientReplacements[access] = SyntaxFactory
                            .ParseExpression(
                                channel == Channel.Email
                                    ? $"{name}.Recipient.RecipientEmail!.EmailAddress"
                                    : $"{name}.Recipient.RecipientSms!.PhoneNumber"
                            )
                            .WithTriviaFrom(access);
                        continue;
                    }

                    if (
                        use.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "SendersReference" } sameName
                        && sameName.Expression == use
                    )
                    {
                        continue;
                    }

                    return $"reads {name} in a way the migration does not translate";
                }
            }

            var resultReplacements = new Dictionary<SyntaxNode, SyntaxNode>();
            if (resultDeclarator is not null)
            {
                var resultName = resultDeclarator.Identifier.Text;
                foreach (var use in IdentifierUses(resultName, resultDeclarator, scope))
                {
                    if (
                        use.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "OrderId" } orderId
                        && orderId.Expression == use
                    )
                    {
                        resultReplacements[orderId] = SyntaxFactory
                            .ParseExpression($"{resultName}.OrderChainId.ToString()")
                            .WithTriviaFrom(orderId);
                        continue;
                    }

                    return "uses the result other than its OrderId";
                }

                // EmailOrderResponse result = await ...: the declared type changes with the client.
                if (
                    resultDeclarator.Parent is VariableDeclarationSyntax resultDeclaration
                    && !resultDeclaration.Type.IsVar
                    && TrailingName(resultDeclaration.Type) is "EmailOrderResponse" or "SmsOrderResponse"
                )
                {
                    resultReplacements[resultDeclaration.Type] = ReplaceOldType(
                        resultDeclaration.Type,
                        "NotificationOrderResponse"
                    );
                }
            }

            // Commit: the call is rewritable. The new order is written in Apply, once every rewrite is planned.
            _requests[creation] = (request, IndentationOf(creation));
            if (orderDeclaration is { Type.IsVar: false })
            {
                _replacements[orderDeclaration.Type] = SyntaxFactory
                    .IdentifierName("NotificationOrderRequest")
                    .WithTriviaFrom(orderDeclaration.Type);
            }

            foreach (
                var (original, replacement) in recipientReplacements
                    .Concat(resultReplacements)
                    .Concat(labelReplacements)
            )
            {
                _replacements[original] = replacement;
            }

            _rewrittenCalls.Add((invocation, scope, channel));
            var methodName = scope switch
            {
                MethodDeclarationSyntax method => method.Identifier.Text,
                LocalFunctionStatementSyntax localFunction => localFunction.Identifier.Text,
                _ => null,
            };
            if (methodName is not null)
            {
                if (!_rewrittenMethods.TryGetValue(methodName, out var channels))
                {
                    channels = [];
                    _rewrittenMethods[methodName] = channels;
                }

                channels.Add(channel);
            }

            return null;
        }

        /// <summary>
        /// Renames the old exception in the catch clauses of the try blocks around the call. A clause that reads
        /// the message or filters is kept, but reported: the new exception's message is worded differently.
        /// </summary>
        private void PlanCatches(InvocationExpressionSyntax invocation, SyntaxNode scope)
        {
            foreach (
                var tryStatement in invocation.Ancestors().TakeWhile(node => node != scope).OfType<TryStatementSyntax>()
            )
            {
                if (tryStatement.Block.Span.Contains(invocation.Span))
                {
                    PlanCatchClauses(tryStatement);
                }
            }
        }

        /// <summary>
        /// Renames the old exception around calls to a method in this file whose order was rewritten, such as
        /// <c>try { await SendEmail(...); } catch (EmailNotificationException)</c>. Callers in other files are
        /// reported as leftovers instead.
        /// </summary>
        private void PlanCallerCatches()
        {
            if (_rewrittenMethods.Count == 0)
            {
                return;
            }

            foreach (var tryStatement in _file.Root.DescendantNodes().OfType<TryStatementSyntax>())
            {
                var callsRewrittenMethod = tryStatement
                    .Block.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Any(call =>
                        ReceiverName(call.Expression) is { } callee
                        && _rewrittenMethods.ContainsKey(callee.Identifier.Text)
                    );
                if (callsRewrittenMethod)
                {
                    PlanCatchClauses(tryStatement);
                }
            }
        }

        private void PlanCatchClauses(TryStatementSyntax tryStatement)
        {
            if (!_plannedTries.Add(tryStatement))
            {
                return;
            }

            // In v8 a catch for one channel's exception let the other channel's failures through. Renamed, it
            // would catch them as well, so a try around orders of both channels is left to the developer.
            var channels = ChannelsOrderedIn(tryStatement.Block);
            var mixesChannels = channels.Count > 1;

            // Both old exceptions become the new one, and C# refuses a catch that an earlier catch without a
            // filter already covers, such as the one for SMS after the one for email in the same try.
            var caughtWithoutFilter = false;
            foreach (var catchClause in tryStatement.Catches)
            {
                if (
                    catchClause.Declaration?.Type is not { } type
                    || TrailingName(type) is not { } exception
                    || exception is not (EmailException or SmsException or NewException)
                )
                {
                    continue;
                }

                if (mixesChannels && exception is EmailException or SmsException)
                {
                    Block(catchClause, $"catch ({exception}) would catch both channels' failures", exception);
                    continue;
                }

                if (caughtWithoutFilter)
                {
                    Block(
                        catchClause,
                        $"an earlier catch in the same try also becomes catch ({NewException})",
                        exception
                    );
                    continue;
                }

                caughtWithoutFilter = catchClause.Filter is null;
                if (exception == NewException)
                {
                    continue;
                }

                _replacements[type] = ReplaceOldType(type, NewException);

                // The orders this plan can see are not all the try reaches: a method in another file, or one
                // reached through a lambda, may order through the other channel. So when the app orders through
                // both, or the catch is for a channel the try does not visibly order, the developer checks it.
                var catchChannel = exception == EmailException ? Channel.Email : Channel.Sms;
                if (_appOrdersBothChannels || !channels.Contains(catchChannel))
                {
                    _channelChecks.Add((catchClause, exception));
                }

                var variable = catchClause.Declaration.Identifier.Text;
                var readsMessage =
                    variable.Length > 0
                        && catchClause
                            .DescendantNodes()
                            .OfType<MemberAccessExpressionSyntax>()
                            .Any(access =>
                                access.Name.Identifier.Text == "Message"
                                && access.Expression is IdentifierNameSyntax { Identifier.Text: var target }
                                && target == variable
                            )
                    || variable.Length > 0
                        && catchClause
                            .DescendantNodes()
                            .OfType<ConditionalAccessExpressionSyntax>()
                            .Any(access =>
                                access.Expression is IdentifierNameSyntax { Identifier.Text: var target }
                                && target == variable
                                && access
                                    .WhenNotNull.DescendantNodesAndSelf()
                                    .OfType<MemberBindingExpressionSyntax>()
                                    .FirstOrDefault()
                                    ?.Name.Identifier.Text == "Message"
                            );
                if (catchClause.Filter is not null || readsMessage)
                {
                    _messageChecks.Add((catchClause, exception));
                }
            }
        }

        private HashSet<Channel> ChannelsOrderedIn(BlockSyntax block)
        {
            var channels = new HashSet<Channel>();
            foreach (var call in block.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (OrderReceiver(call) is var (_, channel))
                {
                    channels.Add(channel);
                }
                else if (
                    ReceiverName(call.Expression) is { } callee
                    && _rewrittenMethods.TryGetValue(callee.Identifier.Text, out var calleeChannels)
                )
                {
                    channels.UnionWith(calleeChannels);
                }
            }

            return channels;
        }

        /// <summary>
        /// Reads of a local after its declaration, within the block that declares it.
        /// </summary>
        private static IEnumerable<IdentifierNameSyntax> IdentifierUses(
            string name,
            VariableDeclaratorSyntax declarator,
            SyntaxNode fallbackScope
        ) =>
            (declarator.Parent?.Parent?.Parent ?? fallbackScope)
                .DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(id =>
                    id.Identifier.Text == name
                    && !(id.Parent is MemberAccessExpressionSyntax access && access.Name == id)
                    && id.SpanStart > declarator.Span.End
                );

        /// <summary>
        /// <c>order.Recipients[0].EmailAddress</c> (or <c>.MobileNumber</c>), the outer access.
        /// </summary>
        private static MemberAccessExpressionSyntax? RecipientAddressAccess(IdentifierNameSyntax use, Channel channel)
        {
            var address = channel == Channel.Email ? "EmailAddress" : "MobileNumber";
            return
                use.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "Recipients" } recipients
                && recipients.Expression == use
                && recipients.Parent is ElementAccessExpressionSyntax element
                && element.ArgumentList.Arguments is [{ Expression: LiteralExpressionSyntax { Token.ValueText: "0" } }]
                && element.Parent is MemberAccessExpressionSyntax outer
                && outer.Expression == element
                && outer.Name.Identifier.Text == address
                ? outer
                : null;
        }

        private sealed record Request(
            Channel Channel,
            IReadOnlyList<(string Name, ExpressionSyntax Value)> Order,
            ExpressionSyntax Address,
            IReadOnlyList<(string Name, ExpressionSyntax Value)> Settings
        );

        private Request? BuildRequest(
            Channel channel,
            Dictionary<string, ExpressionSyntax> properties,
            out string? reason
        )
        {
            reason = null;
            string[] known =
                channel == Channel.Email
                    ? ["Subject", "Body", "SendersReference", "Recipients", "ContentType", "RequestedSendTime"]
                    : ["SenderNumber", "Body", "SendersReference", "Recipients", "RequestedSendTime"];
            if (properties.Keys.FirstOrDefault(name => !known.Contains(name)) is { } unknown)
            {
                reason = $"sets {unknown}, which the migration does not translate";
                return null;
            }

            if (
                !properties.TryGetValue("Recipients", out var recipients)
                || !properties.TryGetValue("SendersReference", out var sendersReference)
            )
            {
                reason = "the order has no Recipients or SendersReference";
                return null;
            }

            var address = SingleRecipient(recipients, channel, out reason);
            if (address is null)
            {
                return null;
            }

            var guid = _systemInScope ? "Guid" : "System.Guid";
            var dateTime = _systemInScope ? "DateTime" : "System.DateTime";

            if (properties.TryGetValue("RequestedSendTime", out var sendTime) && !IsNow(sendTime))
            {
                reason = "sets RequestedSendTime to a time the migration does not translate";
                return null;
            }

            var settings = new List<(string, ExpressionSyntax)>();
            if (channel == Channel.Email)
            {
                if (
                    !properties.TryGetValue("Subject", out var subject) || !properties.TryGetValue("Body", out var body)
                )
                {
                    reason = "the order has no Subject or Body";
                    return null;
                }

                settings.Add(("Subject", subject));
                settings.Add(("Body", body));
                if (properties.TryGetValue("ContentType", out var contentType))
                {
                    var value =
                        contentType is LiteralExpressionSyntax literal
                        && literal.IsKind(SyntaxKind.StringLiteralExpression)
                            ? literal.Token.ValueText
                            : null;
                    if (string.Equals(value, "Html", StringComparison.OrdinalIgnoreCase))
                    {
                        settings.Add(("ContentType", SyntaxFactory.ParseExpression("EmailContentType.Html")));
                    }
                    else if (!string.Equals(value, "Plain", StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "sets ContentType to a value the migration does not translate";
                        return null;
                    }
                }
            }
            else
            {
                if (
                    !properties.TryGetValue("SenderNumber", out var sender)
                    || !properties.TryGetValue("Body", out var body)
                )
                {
                    reason = "the order has no SenderNumber or Body";
                    return null;
                }

                settings.Add(("Sender", sender));
                settings.Add(("Body", body));
            }

            return new Request(
                channel,
                [
                    ("IdempotencyId", SyntaxFactory.ParseExpression($"{guid}.NewGuid().ToString()")),
                    ("SendersReference", sendersReference),
                    // Altinn Notifications refuses a send time before it receives the order, and the app's own
                    // "now" is always earlier, so the order asks for a minute from now.
                    ("RequestedSendTime", SyntaxFactory.ParseExpression($"{dateTime}.UtcNow.AddMinutes(1)")),
                ],
                address,
                settings
            );
        }

        private static bool IsNow(ExpressionSyntax expression) =>
            expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Now" or "UtcNow" } access
            && access.Expression.ToString() is "DateTime" or "System.DateTime";

        /// <summary>
        /// The single recipient's address expression, or <c>null</c> with the reason.
        /// </summary>
        private static ExpressionSyntax? SingleRecipient(
            ExpressionSyntax recipients,
            Channel channel,
            out string? reason
        )
        {
            reason = null;
            IReadOnlyList<ExpressionSyntax>? elements = recipients switch
            {
                CollectionExpressionSyntax collection
                    when collection.Elements.All(static e => e is ExpressionElementSyntax) =>
                [
                    .. collection.Elements.Cast<ExpressionElementSyntax>().Select(static e => e.Expression),
                ],
                // A collection built from arguments, such as new List<EmailRecipient>(others) { ... }, can hold
                // more recipients than its initializer shows.
                BaseObjectCreationExpressionSyntax { Initializer: { } init } creation
                    when init.IsKind(SyntaxKind.CollectionInitializerExpression)
                        && creation.ArgumentList is not { Arguments.Count: > 0 } => [.. init.Expressions],
                ArrayCreationExpressionSyntax { Initializer: { } init } => [.. init.Expressions],
                ImplicitArrayCreationExpressionSyntax { Initializer: var init } => [.. init.Expressions],
                _ => null,
            };
            if (elements is null)
            {
                reason = "the recipients are not written out in the order";
                return null;
            }

            if (elements.Count != 1)
            {
                reason = $"the order has {elements.Count} recipients; {NewClient} takes one recipient per order";
                return null;
            }

            var recipientType = channel == Channel.Email ? "EmailRecipient" : "SmsRecipient";
            if (
                elements[0]
                    is not BaseObjectCreationExpressionSyntax
                    {
                        ArgumentList.Arguments: [{ NameColon: null } argument]
                    } element
                || (
                    element is ObjectCreationExpressionSyntax explicitElement
                    && TrailingName(explicitElement.Type) != recipientType
                )
                || element.Initializer is not null
            )
            {
                reason =
                    channel == Channel.Email
                        ? "the recipient is not written as new EmailRecipient(address)"
                        : "the recipient is not written as new SmsRecipient(mobileNumber)";
                return null;
            }

            return argument.Expression;
        }

        /// <summary>
        /// The text of a value moved into the new order, with the rewrites planned inside it, such as a read of an
        /// earlier order's result.
        /// </summary>
        private string Render(ExpressionSyntax value)
        {
            if (_replacements.TryGetValue(value, out var whole))
            {
                return whole.ToString();
            }

            var nested = _replacements.Keys.Where(key => key != value && value.Contains(key)).ToArray();
            return nested.Length == 0
                ? value.ToString()
                : value.ReplaceNodes(nested, (original, _) => _replacements[original]).ToString();
        }

        private string Format(Request request, string indentation)
        {
            const string unit = "    ";
            var builder = new StringBuilder();
            void Line(int depth, string text) =>
                builder
                    .Append(indentation)
                    .Append(new StringBuilder().Insert(0, unit, depth))
                    .Append(text)
                    .Append(_newLine);

            builder.Append("new NotificationOrderRequest").Append(_newLine);
            Line(0, "{");
            foreach (var (name, value) in request.Order)
            {
                Line(1, $"{name} = {Render(value)},");
            }

            Line(1, "Recipient = new NotificationRecipient");
            Line(1, "{");
            var (recipientProperty, recipientType, addressProperty, settingsType) =
                request.Channel == Channel.Email
                    ? ("RecipientEmail", "RecipientEmail", "EmailAddress", "EmailSendingOptions")
                    : ("RecipientSms", "RecipientSms", "PhoneNumber", "SmsSendingOptions");
            Line(2, $"{recipientProperty} = new {recipientType}");
            Line(2, "{");
            Line(3, $"{addressProperty} = {Render(request.Address)},");
            Line(3, $"Settings = new {settingsType}");
            Line(3, "{");
            foreach (var (name, value) in request.Settings)
            {
                Line(4, $"{name} = {Render(value)},");
            }

            Line(3, "},");
            Line(2, "},");
            Line(1, "},");
            builder.Append(indentation).Append('}');
            return builder.ToString();
        }

        /// <summary>
        /// The leading whitespace of the line the statement holding <paramref name="node"/> starts on.
        /// </summary>
        private static string IndentationOf(SyntaxNode node)
        {
            var statement = node.FirstAncestorOrSelf<StatementSyntax>() ?? node;
            var text = statement.SyntaxTree.GetText();
            var line = text.Lines.GetLineFromPosition(statement.SpanStart).ToString();
            return line[..(line.Length - line.TrimStart().Length)];
        }

        /// <summary>
        /// The channels of the old clients the file declares.
        /// </summary>
        public static IEnumerable<Channel> ClientChannels(CompilationUnitSyntax root) => ClientMembers(root).Values;

        private static Dictionary<string, Channel> ClientMembers(CompilationUnitSyntax root)
        {
            var members = new Dictionary<string, Channel>(StringComparer.Ordinal);
            foreach (var node in root.DescendantNodes())
            {
                var (type, names) = node switch
                {
                    ParameterSyntax { Type: { } t } parameter => (t, new[] { parameter.Identifier.Text }),
                    FieldDeclarationSyntax field => (
                        field.Declaration.Type,
                        field.Declaration.Variables.Select(static v => v.Identifier.Text).ToArray()
                    ),
                    PropertyDeclarationSyntax property => (property.Type, new[] { property.Identifier.Text }),
                    _ => ((TypeSyntax?)null, Array.Empty<string>()),
                };
                if (type is null || ChannelOf(type) is not { } channel)
                {
                    continue;
                }

                foreach (var name in names)
                {
                    members[name] = channel;
                }
            }

            return members;
        }

        /// <summary>
        /// Client fields and properties that are not private.
        /// </summary>
        private static IEnumerable<MemberDeclarationSyntax> ExposedClientMembers(CompilationUnitSyntax root) =>
            root.DescendantNodes()
                .OfType<MemberDeclarationSyntax>()
                .Where(static member =>
                    member switch
                    {
                        FieldDeclarationSyntax field => ChannelOf(field.Declaration.Type) is not null,
                        PropertyDeclarationSyntax property => ChannelOf(property.Type) is not null,
                        _ => false,
                    }
                    && member.Modifiers.Any(static modifier =>
                        modifier.IsKind(SyntaxKind.PublicKeyword)
                        || modifier.IsKind(SyntaxKind.InternalKeyword)
                        || modifier.IsKind(SyntaxKind.ProtectedKeyword)
                    )
                );

        /// <summary>
        /// Partial classes that hold a client, whose other parts may be in other files.
        /// </summary>
        private static IEnumerable<TypeDeclarationSyntax> PartialTypesWithClients(CompilationUnitSyntax root) =>
            ClientTypeSyntaxes(root)
                .Select(static type => type.FirstAncestorOrSelf<TypeDeclarationSyntax>())
                .OfType<TypeDeclarationSyntax>()
                .Where(static type => type.Modifiers.Any(static modifier => modifier.IsKind(SyntaxKind.PartialKeyword)))
                .Distinct();

        private static IEnumerable<TypeSyntax> ClientTypeSyntaxes(CompilationUnitSyntax root) =>
            root.DescendantNodes()
                .Select(static node =>
                    node switch
                    {
                        ParameterSyntax { Type: { } t } => t,
                        FieldDeclarationSyntax field => field.Declaration.Type,
                        PropertyDeclarationSyntax property => property.Type,
                        _ => null,
                    }
                )
                .OfType<TypeSyntax>()
                .Where(static type => ChannelOf(type) is not null);

        private static Channel? ChannelOf(TypeSyntax type) =>
            TrailingName(type is NullableTypeSyntax nullable ? nullable.ElementType : type) switch
            {
                EmailClient => Channel.Email,
                SmsClient => Channel.Sms,
                _ => null,
            };

        private static string? TrailingName(TypeSyntax type) =>
            type switch
            {
                SimpleNameSyntax simple => simple.Identifier.Text,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
                _ => null,
            };

        /// <summary>
        /// Replaces an old model type with its new one. The new types live in another namespace, so a qualified
        /// name is replaced whole.
        /// </summary>
        private static TypeSyntax ReplaceOldType(TypeSyntax type, string newName) =>
            type is SimpleNameSyntax
                ? RenameType(type, newName)
                : SyntaxFactory.ParseTypeName($"{FutureNamespace}.{newName}").WithTriviaFrom(type);

        /// <summary>
        /// Renames the type's own name, keeping any qualifier, nullability and trivia.
        /// </summary>
        private static TypeSyntax RenameType(TypeSyntax type, string newName) =>
            type switch
            {
                NullableTypeSyntax nullable => nullable.WithElementType(RenameType(nullable.ElementType, newName)),
                QualifiedNameSyntax qualified => qualified.WithRight(
                    SyntaxFactory.IdentifierName(newName).WithTriviaFrom(qualified.Right)
                ),
                AliasQualifiedNameSyntax alias => alias.WithName(
                    SyntaxFactory.IdentifierName(newName).WithTriviaFrom(alias.Name)
                ),
                _ => SyntaxFactory.IdentifierName(newName).WithTriviaFrom(type),
            };
    }
}
