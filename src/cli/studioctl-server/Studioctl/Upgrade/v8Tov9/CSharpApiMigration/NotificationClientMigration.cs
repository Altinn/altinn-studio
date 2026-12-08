using System.Text;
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
/// Each request gets a new <c>IdempotencyId</c>, so every call sends, as the old clients did. An app that wants
/// a retried hook to send only once can replace it with a stable id.
/// </para>
/// </remarks>
internal sealed class NotificationClientMigration
{
    internal const string EmailClient = "IEmailNotificationClient";
    internal const string SmsClient = "ISmsNotificationClient";
    private const string NewClient = "INotificationOrderClient";
    private const string EmailException = "EmailNotificationException";
    private const string SmsException = "SmsNotificationException";
    private const string NewException = "NotificationOrderException";
    private const string FutureNamespace = "Altinn.App.Core.Models.Notifications.Future";

    /// <summary>The old API's names, reported wherever they are still referenced after the rewrite.</summary>
    internal static readonly IReadOnlySet<string> ObsoleteNames = new HashSet<string>(StringComparer.Ordinal)
    {
        EmailClient,
        SmsClient,
        EmailException,
        SmsException,
    };

    private readonly CSharpSourceScanner _scanner;

    public NotificationClientMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate()
    {
        var rewrites = new List<string>();
        var unresolved = new List<string>();
        var messageChecks = new List<string>();
        var unresolvedFiles = new HashSet<string>(StringComparer.Ordinal);

        // Snapshot: Update replaces list entries, which would invalidate a live enumerator.
        foreach (var file in _scanner.Files.ToArray())
        {
            var plan = FilePlan.Create(file);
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
        }

        var leftovers = _scanner
            .Files.Where(file => !unresolvedFiles.Contains(file.RelativePath))
            .SelectMany(file => CSharpSyntaxQueries.TypeReferences(file, ObsoleteNames))
            .Distinct()
            .OrderBy(static match => match.RelativePath, StringComparer.Ordinal)
            .ThenBy(static match => match.Line)
            .Select(static match => $"{match.Location}: {match.Symbol}")
            .ToList();

        var messages = new List<UpgradeMessage>();
        if (rewrites.Count > 0)
        {
            messages.Warn(
                $"Moved email and SMS notifications from {EmailClient} and {SmsClient} to {NewClient}, which uses "
                    + "POST /future/orders. Each order gets a new IdempotencyId, so every call sends, as before. To "
                    + "send only once when a hook is retried, use a stable id instead. Rewrites:"
            );
            messages.WarnRange(rewrites);
        }

        if (unresolved.Count > 0)
        {
            messages.Todo(
                $"These files still order notifications through {EmailClient} or {SmsClient}, which call Altinn "
                    + "Notifications endpoints that are being removed. They are left unchanged. Move every order in "
                    + $"them to {NewClient}, with one NotificationOrderRequest per recipient: "
                    + V9MigrationDocs.Notifications
            );
            messages.WarnRange(unresolved);
        }

        if (messageChecks.Count > 0)
        {
            messages.Todo(
                $"These catch blocks now catch {NewException}. They test the exception's message or filter on it, "
                    + "and the message has a different format (for example StatusCode=404 instead of NotFound). "
                    + "Check that the condition still matches:"
            );
            messages.WarnRange(messageChecks);
        }

        if (leftovers.Count > 0)
        {
            messages.Todo(
                $"These references to the old notification clients or their exceptions remain. {NewClient} throws "
                    + $"{NewException}, so a catch for {EmailException} or {SmsException} no longer sees its failures:"
            );
            messages.WarnRange(leftovers);
        }

        return new MigrationResult(messages);
    }

    private enum Channel
    {
        Email,
        Sms,
    }

    /// <summary>Everything one file needs: the replacements, or why the file cannot be rewritten.</summary>
    private sealed class FilePlan
    {
        private readonly ScannedCSharpFile _file;
        private readonly Dictionary<string, Channel> _clientMembers;
        private readonly Dictionary<SyntaxNode, SyntaxNode> _replacements = [];
        private readonly HashSet<SyntaxNode> _accountedMemberReferences = [];
        private readonly HashSet<string> _rewrittenMethods = new(StringComparer.Ordinal);
        private readonly string _newLine;
        private readonly bool _systemInScope;

        private FilePlan(ScannedCSharpFile file, Dictionary<string, Channel> clientMembers)
        {
            _file = file;
            _clientMembers = clientMembers;
            var text = file.Root.ToFullString();
            _newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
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

        public List<string> Rewrites { get; } = [];

        public List<string> Unresolved { get; } = [];

        public List<string> MessageChecks { get; } = [];

        /// <summary>A plan for <paramref name="file"/>, or <c>null</c> when it declares no old client.</summary>
        public static FilePlan? Create(ScannedCSharpFile file)
        {
            var members = ClientMembers(file.Root);
            if (members.Count == 0)
            {
                return null;
            }

            var plan = new FilePlan(file, members);
            plan.Build();
            return plan;
        }

        public CompilationUnitSyntax Apply()
        {
            var root = _file.Root.ReplaceNodes(_replacements.Keys, (original, _) => _replacements[original]);
            if (
                !root.Usings.Any(static u => u.Alias is null && u.Name?.ToString() == FutureNamespace)
                && Rewrites.Count > 0
            )
            {
                var directive = SyntaxFactory
                    .UsingDirective(SyntaxFactory.ParseName(FutureNamespace))
                    .NormalizeWhitespace()
                    .WithTrailingTrivia(SyntaxFactory.EndOfLine(_newLine));
                root =
                    root.Usings.Count > 0
                        ? root.InsertNodesAfter(root.Usings.Last(), [directive])
                        : root.WithUsings(root.Usings.Add(directive));
            }

            return root;
        }

        private string Location(SyntaxNode node) => $"{_file.RelativePath}:{_file.GetLine(node)}";

        private void Build()
        {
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
                    Unresolved.Add($"{Location(invocation)}: {reason}");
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

                Unresolved.Add($"{Location(reference)}: uses {reference.Identifier.Text} other than to order");
            }

            if (Unresolved.Count > 0)
            {
                return;
            }

            foreach (var type in ClientTypeSyntaxes(_file.Root))
            {
                _replacements[type] = RenameType(type, NewClient);
            }

            PlanCallerCatches();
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

        /// <summary><c>_client = client;</c> in a constructor: both sides are clients whose type changes together.</summary>
        private bool IsClientAssignment(IdentifierNameSyntax reference)
        {
            var node = reference.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access
                ? access
                : (ExpressionSyntax)reference;
            return node.Parent is AssignmentExpressionSyntax assignment
                && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                && ReceiverName(assignment.Left) is { } left
                && ReceiverName(assignment.Right) is { } right
                && _clientMembers.ContainsKey(left.Identifier.Text)
                && _clientMembers.ContainsKey(right.Identifier.Text);
        }

        /// <summary>Plans one <c>Order</c> call; returns why it cannot be rewritten, or <c>null</c>.</summary>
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

            var argument = invocation.ArgumentList.Arguments[0].Expression;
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
                    return $"the order is not built with an object initializer in the same method";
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

                    return $"uses the result other than its OrderId";
                }
            }

            // Commit: the call is rewritable.
            var indentation = IndentationOf(creation);
            _replacements[creation] = SyntaxFactory
                .ParseExpression(Format(request, indentation))
                .WithTriviaFrom(creation);
            if (orderDeclaration is { Type.IsVar: false })
            {
                _replacements[orderDeclaration.Type] = SyntaxFactory
                    .IdentifierName("NotificationOrderRequest")
                    .WithTriviaFrom(orderDeclaration.Type);
            }

            foreach (var (original, replacement) in recipientReplacements.Concat(resultReplacements))
            {
                _replacements[original] = replacement;
            }

            PlanCatches(invocation, scope);
            if (scope is MethodDeclarationSyntax method)
            {
                _rewrittenMethods.Add(method.Identifier.Text);
            }
            else if (scope is LocalFunctionStatementSyntax localFunction)
            {
                _rewrittenMethods.Add(localFunction.Identifier.Text);
            }

            Rewrites.Add(
                $"{Location(invocation)}: {(channel == Channel.Email ? EmailClient : SmsClient)}.Order -> {NewClient}.Order"
            );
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
                        && _rewrittenMethods.Contains(callee.Identifier.Text)
                    );
                if (callsRewrittenMethod)
                {
                    PlanCatchClauses(tryStatement);
                }
            }
        }

        private void PlanCatchClauses(TryStatementSyntax tryStatement)
        {
            foreach (var catchClause in tryStatement.Catches)
            {
                if (
                    catchClause.Declaration?.Type is not { } type
                    || TrailingName(type) is not (EmailException or SmsException)
                    || _replacements.ContainsKey(type)
                )
                {
                    continue;
                }

                _replacements[type] = RenameType(type, NewException);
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
                        );
                if (catchClause.Filter is not null || readsMessage)
                {
                    MessageChecks.Add($"{Location(catchClause)}: catch ({TrailingName(type)})");
                }
            }
        }

        /// <summary>Reads of a local after its declaration, within the block that declares it.</summary>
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

        /// <summary><c>order.Recipients[0].EmailAddress</c> (or <c>.MobileNumber</c>), the outer access.</summary>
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
            IReadOnlyList<(string Name, string Value)> Order,
            string Address,
            IReadOnlyList<(string Name, string Value)> Settings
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

            var settings = new List<(string, string)>();
            if (channel == Channel.Email)
            {
                if (
                    !properties.TryGetValue("Subject", out var subject) || !properties.TryGetValue("Body", out var body)
                )
                {
                    reason = "the order has no Subject or Body";
                    return null;
                }

                settings.Add(("Subject", subject.ToString()));
                settings.Add(("Body", body.ToString()));
                if (properties.TryGetValue("ContentType", out var contentType))
                {
                    var value =
                        contentType is LiteralExpressionSyntax literal
                        && literal.IsKind(SyntaxKind.StringLiteralExpression)
                            ? literal.Token.ValueText
                            : null;
                    if (string.Equals(value, "Html", StringComparison.OrdinalIgnoreCase))
                    {
                        settings.Add(("ContentType", "EmailContentType.Html"));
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

                settings.Add(("Sender", sender.ToString()));
                settings.Add(("Body", body.ToString()));
            }

            return new Request(
                channel,
                [
                    ("IdempotencyId", $"{guid}.NewGuid().ToString()"),
                    ("SendersReference", sendersReference.ToString()),
                    ("RequestedSendTime", $"{dateTime}.UtcNow"),
                ],
                address,
                settings
            );
        }

        private static bool IsNow(ExpressionSyntax expression) =>
            expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Now" or "UtcNow" } access
            && access.Expression.ToString() is "DateTime" or "System.DateTime";

        /// <summary>The single recipient's address expression, or <c>null</c> with the reason.</summary>
        private static string? SingleRecipient(ExpressionSyntax recipients, Channel channel, out string? reason)
        {
            reason = null;
            IReadOnlyList<ExpressionSyntax>? elements = recipients switch
            {
                CollectionExpressionSyntax collection
                    when collection.Elements.All(static e => e is ExpressionElementSyntax) =>
                [
                    .. collection.Elements.Cast<ExpressionElementSyntax>().Select(static e => e.Expression),
                ],
                BaseObjectCreationExpressionSyntax { Initializer: { } init }
                    when init.IsKind(SyntaxKind.CollectionInitializerExpression) => [.. init.Expressions],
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

            return argument.Expression.ToString();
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
                Line(1, $"{name} = {value},");
            }

            Line(1, "Recipient = new NotificationRecipient");
            Line(1, "{");
            var (recipientProperty, recipientType, addressProperty, settingsType) =
                request.Channel == Channel.Email
                    ? ("RecipientEmail", "RecipientEmail", "EmailAddress", "EmailSendingOptions")
                    : ("RecipientSms", "RecipientSms", "PhoneNumber", "SmsSendingOptions");
            Line(2, $"{recipientProperty} = new {recipientType}");
            Line(2, "{");
            Line(3, $"{addressProperty} = {request.Address},");
            Line(3, $"Settings = new {settingsType}");
            Line(3, "{");
            foreach (var (name, value) in request.Settings)
            {
                Line(4, $"{name} = {value},");
            }

            Line(3, "},");
            Line(2, "},");
            Line(1, "},");
            builder.Append(indentation).Append('}');
            return builder.ToString();
        }

        /// <summary>The leading whitespace of the line the statement holding <paramref name="node"/> starts on.</summary>
        private static string IndentationOf(SyntaxNode node)
        {
            var statement = node.FirstAncestorOrSelf<StatementSyntax>() ?? node;
            var text = statement.SyntaxTree.GetText();
            var line = text.Lines.GetLineFromPosition(statement.SpanStart).ToString();
            return line[..(line.Length - line.TrimStart().Length)];
        }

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

        /// <summary>Renames the type's own name, keeping any qualifier, nullability and trivia.</summary>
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
