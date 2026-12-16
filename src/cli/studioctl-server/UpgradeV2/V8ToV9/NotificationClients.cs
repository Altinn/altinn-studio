using System.Text;
using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves email and SMS orders from <c>IEmailNotificationClient</c> and <c>ISmsNotificationClient</c>, which v9 does not
/// have, to <c>INotificationOrderClient</c>. The old clients call <c>POST /orders/email</c> and <c>POST /orders/sms</c>,
/// which Altinn Notifications is removing. The new one calls <c>POST /future/orders</c>, takes one recipient per
/// order, and has the same <c>Order</c> method, so the call itself stays.
/// </summary>
/// <remarks>
/// The apps that order through the old clients almost all do it as the documentation shows: the order is a local built
/// with an object initializer in the method that orders, it has one recipient written out, and the result is at most
/// logged. That translates one to one. A file is changed only when every order in it does, since the type of its
/// clients changes with them. Every other file is left, and each reason is reported, as is every reference to the old
/// types that stays: a catch of <c>EmailNotificationException</c> elsewhere would stop seeing failures without a word.
/// <para>
/// With the project the compiler says which types are the app library's. Without it, a type is the client when the
/// code imports its namespace, or writes it, and the app declares no type of that name.
/// </para>
/// </remarks>
internal sealed class NotificationClients : IMigration
{
    private const string Features = "Altinn.App.Core.Features";
    private const string Future = "Altinn.App.Core.Models.Notifications.Future";
    private const string NewClient = "INotificationOrderClient";
    private const string NewException = "NotificationOrderException";
    private const string NewResponse = "NotificationOrderResponse";
    private const string Docs =
        "https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/notifications/";

    /// <summary>What one of the old clients is called and orders with in v8, and what its order becomes in v9.</summary>
    private sealed record Channel(
        string Client,
        string Models,
        string Order,
        string Recipient,
        string Response,
        string Exception,
        string Parameter,
        string Address,
        string[] Properties,
        string NewRecipient,
        string NewAddress,
        string Settings
    );

    private static readonly Channel _email = new(
        "IEmailNotificationClient",
        "Altinn.App.Core.Models.Notifications.Email",
        "EmailNotification",
        "EmailRecipient",
        "EmailOrderResponse",
        "EmailNotificationException",
        "emailNotification",
        "EmailAddress",
        ["Subject", "Body", "SendersReference", "Recipients", "ContentType", "RequestedSendTime"],
        "RecipientEmail",
        "EmailAddress",
        "EmailSendingOptions"
    );

    private static readonly Channel _sms = new(
        "ISmsNotificationClient",
        "Altinn.App.Core.Models.Notifications.Sms",
        "SmsNotification",
        "SmsRecipient",
        "SmsOrderResponse",
        "SmsNotificationException",
        "smsNotification",
        "MobileNumber",
        ["SenderNumber", "Body", "SendersReference", "Recipients", "RequestedSendTime"],
        "RecipientSms",
        "PhoneNumber",
        "SmsSendingOptions"
    );

    private static readonly Channel[] _channels = [_email, _sms];

    // The types v9 does not have, by their names.
    private static readonly Dictionary<string, string> _removed = _channels
        .SelectMany(channel =>
            new[] { (channel.Client, Features) }.Concat(
                new[] { channel.Order, channel.Recipient, channel.Response, channel.Exception }.Select(name =>
                    (name, channel.Models)
                )
            )
        )
        .ToDictionary(type => type.Item1, type => type.Item2 + "." + type.Item1, StringComparer.Ordinal);

    public string Id => "csharp.notificationClients";
    public string Name => "Notification clients";
    public string CleanMessage => "No obsolete email or SMS notification clients in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            var plans = files.Select(file => new Plan(file, names)).ToList();
            // A catch of one channel's exception may be far from the other channel's orders, in another file too, so
            // whether the app orders through both is decided for the app. One that uses the new client already may
            // order either channel through it.
            bool both =
                plans.SelectMany(plan => plan.Clients.Values).Distinct().Count() > 1
                || plans.Any(plan => plan.UsesNewClient());
            foreach (var plan in plans)
            {
                if (plan.Clients.Count == 0)
                {
                    plan.ReportLeftovers(run);
                    continue;
                }
                plan.Build(both);
                plan.Report(run);
            }
        });
    }

    /// <summary>What one file needs: the new tree, or why it cannot be changed.</summary>
    private sealed class Plan
    {
        private readonly CSharpFile _file;
        private readonly CSharpNames _names;
        private readonly string _newLine;
        private readonly Dictionary<SyntaxNode, SyntaxNode> _replacements = [];
        private readonly Dictionary<BaseObjectCreationExpressionSyntax, Request> _requests = [];
        private readonly HashSet<SyntaxNode> _receivers = [];
        private readonly List<(InvocationExpressionSyntax Call, SyntaxNode Scope, Channel Channel)> _calls = [];
        private readonly Dictionary<string, HashSet<Channel>> _ordering = new(StringComparer.Ordinal);
        private readonly HashSet<TryStatementSyntax> _tries = [];
        private readonly List<(CatchClauseSyntax Catch, string Exception)> _messageChecks = [];
        private readonly List<(CatchClauseSyntax Catch, string Exception)> _channelChecks = [];
        private readonly List<(SyntaxNode Node, string Reason, string Symbol)> _blocked = [];

        public Plan(CSharpFile file, CSharpNames names)
        {
            _file = file;
            _names = names;
            _newLine = file
                .Root.DescendantTrivia()
                .FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                .ToString()
                is { Length: > 0 } found
                ? found
                : "\n";
            foreach (var (type, members) in Declared(file.Root))
            {
                if (ChannelOf(type) is not { } channel)
                    continue;
                foreach (var member in members)
                    Clients[member] = channel;
            }
        }

        /// <summary>The fields, properties and parameters of the file that are a client, by name.</summary>
        public Dictionary<string, Channel> Clients { get; } = new(StringComparer.Ordinal);

        public bool UsesNewClient() =>
            _file
                .Root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Any(name => name.Identifier.Text == NewClient && IsLibraryType(name, Features + "." + NewClient));

        public void Build(bool both)
        {
            // Other code could order through a client it can reach, and would not compile when its type changes.
            foreach (var member in _file.Root.DescendantNodes().OfType<MemberDeclarationSyntax>())
            {
                var type = member switch
                {
                    FieldDeclarationSyntax field => field.Declaration.Type,
                    PropertyDeclarationSyntax property => property.Type,
                    _ => null,
                };
                if (
                    type is not null
                    && ChannelOf(type) is not null
                    && member.Modifiers.Any(modifier =>
                        modifier.Kind()
                            is SyntaxKind.PublicKeyword
                                or SyntaxKind.InternalKeyword
                                or SyntaxKind.ProtectedKeyword
                    )
                )
                    Block(member, "other code can reach the client and order through it");
            }
            // The other parts of a partial class can order through its client, in files this plan does not change.
            foreach (
                var partial in Declared(_file.Root)
                    .Where(declared => ChannelOf(declared.Type) is not null)
                    .Select(declared => declared.Type.FirstAncestorOrSelf<TypeDeclarationSyntax>())
                    .OfType<TypeDeclarationSyntax>()
                    .Where(type => type.Modifiers.Any(SyntaxKind.PartialKeyword))
                    .Distinct()
            )
                Block(partial, "the class is partial, and its other parts may order", partial.Identifier.Text);

            foreach (var call in _file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Ordered(call) is not var (receiver, channel))
                    continue;
                _receivers.Add(receiver);
                if (PlanCall(call, channel) is { } reason)
                    Block(call, reason, channel.Client + ".Order");
            }

            // Any other use of a client could pass it on to code that does not take the new type.
            foreach (var reference in References())
            {
                if (!_receivers.Contains(reference) && !IsHandedOn(reference))
                    Block(
                        reference,
                        $"uses {reference.Identifier.Text} other than to order",
                        reference.Identifier.Text
                    );
            }
            if (_blocked.Count > 0)
                return;

            foreach (var (type, _) in Declared(_file.Root))
            {
                if (ChannelOf(type) is not null)
                    _replacements[type] = Renamed(type, NewClient);
            }
            // A catch is planned when every call is, since it must know every order its try makes.
            foreach (var (call, scope, _) in _calls)
            {
                foreach (var tried in call.Ancestors().TakeWhile(node => node != scope).OfType<TryStatementSyntax>())
                {
                    if (tried.Block.Span.Contains(call.Span))
                        PlanCatches(tried, both);
                }
            }
            // A catch around a call of a method of the file that orders, such as
            // try { await SendEmail(...); } catch (EmailNotificationException). Callers in other files are leftovers.
            foreach (var tried in _file.Root.DescendantNodes().OfType<TryStatementSyntax>())
            {
                if (
                    tried
                        .Block.DescendantNodes()
                        .OfType<InvocationExpressionSyntax>()
                        .Any(call =>
                            Receiver(call.Expression) is { } callee && _ordering.ContainsKey(callee.Identifier.Text)
                        )
                )
                    PlanCatches(tried, both);
            }

            // An order or a catch inside the values of another order would be in text that is written anew.
            foreach (
                var node in _calls
                    .Select(call => (SyntaxNode)call.Call)
                    .Concat(_messageChecks.Select(check => check.Catch))
                    .Concat(_channelChecks.Select(check => check.Catch))
                    .Where(node => _requests.Keys.Any(creation => creation.Span.Contains(node.Span)))
            )
                Block(node, "is inside another order's values");
        }

        public void Report(MigrationRun run)
        {
            if (_blocked.Count > 0)
            {
                foreach (var (node, reason, symbol) in _blocked)
                {
                    run.Report(
                        Finding.Manual(
                            "csharp.rewrite.notifications.portOrders",
                            $"{_file.Path}:{Line(node)} {reason}, so {_file.Path} is left as it is. It orders "
                                + $"notifications through {_email.Client} or {_sms.Client}, which v9 does not have. Move "
                                + $"every order in it to {NewClient}, with one NotificationOrderRequest per recipient: "
                                + Docs,
                            [new Evidence(_file.Path, Line(node), symbol)]
                        )
                    );
                }
                return;
            }

            foreach (var (call, _, channel) in _calls)
            {
                run.Report(
                    Finding.Changed(
                        "csharp.rewrite.notifications.moveOrders",
                        $"Moved the order at {_file.Path}:{Line(call)} from {channel.Client} to {NewClient}, which uses "
                            + "POST /future/orders. The order gets a new IdempotencyId, so every call sends, as before. "
                            + "When you move the code to a v9 hook, use the hook's context.StepId instead, so that a "
                            + "retried hook sends only once. The order asks to be sent a minute after the call, since "
                            + "Altinn Notifications refuses a send time that has passed.",
                        [new Evidence(_file.Path, Line(call), channel.Client + ".Order")]
                    )
                );
            }
            foreach (var (clause, exception) in _messageChecks)
            {
                run.Report(
                    Finding.Manual(
                        "csharp.rewrite.notifications.checkMessage",
                        $"The catch at {_file.Path}:{Line(clause)} catches {NewException} now, in place of {exception}. "
                            + "It reads or filters on the message, which is written differently (StatusCode=404 in "
                            + "place of NotFound). Check that the condition still holds.",
                        [new Evidence(_file.Path, Line(clause), exception)]
                    )
                );
            }
            foreach (var (clause, exception) in _channelChecks)
            {
                run.Report(
                    Finding.Manual(
                        "csharp.rewrite.notifications.checkChannels",
                        $"The catch at {_file.Path}:{Line(clause)} catches {NewException} now, in place of {exception}. "
                            + "Email and SMS orders both throw it, where each threw its own in v8. Check that it should "
                            + "catch both.",
                        [new Evidence(_file.Path, Line(clause), exception)]
                    )
                );
            }
            // Ask semantics and compare replacement spans against the opened tree before replacing it.
            ReportLeftovers(run);
            _file.Replace(Apply());
        }

        // References to the old types and imports of their namespaces that the plan does not change.
        public void ReportLeftovers(MigrationRun run)
        {
            // A file the plan changes loses its imports of the old namespaces.
            var changed = _replacements.Keys.Concat(_requests.Keys).ToList();
            if (Clients.Count == 0)
            {
                foreach (var directive in _file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
                {
                    if (Imports(directive).Any(IsOldNamespace))
                        run.Report(Leftover(directive, $"using {directive.Name}"));
                }
            }
            foreach (var name in _file.Root.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (
                    _removed.TryGetValue(name.Identifier.Text, out var fullName)
                    && name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                    && !changed.Any(node => node.Span.Contains(name.Span))
                    && (
                        _file.Semantics is null ? !_names.Declares(name.Identifier.Text) : IsLibraryType(name, fullName)
                    )
                )
                    run.Report(Leftover(name, name.Identifier.Text));
            }
        }

        private Finding Leftover(SyntaxNode node, string what) =>
            Finding.Manual(
                "csharp.rewrite.notifications.removeReferences",
                $"{_file.Path}:{Line(node)} refers to {what}, of the old notification clients, which v9 does not have. "
                    + $"Remove it. {NewClient} throws {NewException}.",
                [new Evidence(_file.Path, Line(node), what)]
            );

        private void Block(SyntaxNode node, string reason, string symbol = "") => _blocked.Add((node, reason, symbol));

        // The call of Order of a client, and its receiver.
        private (IdentifierNameSyntax Receiver, Channel Channel)? Ordered(InvocationExpressionSyntax call) =>
            call.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Order" } access
            && Receiver(access.Expression) is { } receiver
            && Clients.TryGetValue(receiver.Identifier.Text, out var channel)
                ? (receiver, channel)
                : null;

        // The names in the file that are a client, but not a member of something else of that name.
        private IEnumerable<IdentifierNameSyntax> References() =>
            _file
                .Root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name =>
                    Clients.ContainsKey(name.Identifier.Text)
                    && !(
                        name.Parent is MemberAccessExpressionSyntax access
                        && access.Name == name
                        && access.Expression is not ThisExpressionSyntax
                    )
                );

        // Whether a reference hands the client to another client of the file, whose type changes with it: _client =
        // client, a field initialized from a primary constructor parameter, either with ?? throw, and nameof(client).
        private bool IsHandedOn(IdentifierNameSyntax reference)
        {
            ExpressionSyntax node = reference.Parent
                is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access
                ? access
                : reference;
            if (
                node.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invocation }
                && invocation.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" }
            )
                return true;
            if (node.Parent is BinaryExpressionSyntax guard && guard.Left == node && IsClient(guard))
                node = guard;
            return node.Parent switch
            {
                AssignmentExpressionSyntax assignment => assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    && IsClient(assignment.Left)
                    && IsClient(assignment.Right),
                EqualsValueClauseSyntax
                {
                    Parent.Parent: VariableDeclarationSyntax { Parent: FieldDeclarationSyntax } field
                } => ChannelOf(field.Type) is not null && IsClient(node),
                _ => false,
            };
        }

        // A client, or one with ?? throw after it.
        private bool IsClient(ExpressionSyntax expression)
        {
            if (
                expression is BinaryExpressionSyntax { Right: ThrowExpressionSyntax } guard
                && guard.IsKind(SyntaxKind.CoalesceExpression)
            )
                expression = guard.Left;
            return Receiver(expression) is { } name && Clients.ContainsKey(name.Identifier.Text);
        }

        // Plans one call of Order, or says why it cannot be changed.
        private string? PlanCall(InvocationExpressionSyntax call, Channel channel)
        {
            if (call.ArgumentList.Arguments.Count != 2)
                return "the call does not pass an order and a cancellation token";
            var scope = call.Ancestors()
                .FirstOrDefault(node =>
                    node
                        is BaseMethodDeclarationSyntax
                            or LocalFunctionStatementSyntax
                            or AnonymousFunctionExpressionSyntax
                            or AccessorDeclarationSyntax
                );
            if (scope is null)
                return "the call is not inside a method";
            if (call.Parent is not AwaitExpressionSyntax awaited)
                return "the call is not awaited directly";
            VariableDeclaratorSyntax? result = null;
            if (awaited.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator })
                result = declarator;
            else if (awaited.Parent is not ExpressionStatementSyntax)
                return "the result is used in a way the migration does not follow";

            var planned = new Dictionary<SyntaxNode, SyntaxNode>();
            ArgumentSyntax? order = null;
            foreach (var argument in call.ArgumentList.Arguments)
            {
                if (argument.NameColon?.Name is { } label)
                {
                    // INotificationOrderClient.Order names its parameters request and cancellationToken.
                    string? renamed = label.Identifier.Text switch
                    {
                        var parameter when parameter == channel.Parameter => "request",
                        "ct" or "cancellationToken" => "cancellationToken",
                        _ => null,
                    };
                    if (renamed is null)
                        return $"the call names an argument {label.Identifier.Text} the migration does not translate";
                    planned[label] = SyntaxFactory.IdentifierName(renamed).WithTriviaFrom(label);
                }
                if (
                    order is null
                    && (argument.NameColon is null || argument.NameColon.Name.Identifier.Text == channel.Parameter)
                )
                    order = argument;
            }
            if (order is null)
                return "the call does not pass an order and a cancellation token";

            VariableDeclarationSyntax? local = null;
            var creation = order.Expression as BaseObjectCreationExpressionSyntax;
            if (order.Expression is IdentifierNameSyntax name)
            {
                // The nearest declaration before the call in a block around it, since other blocks may reuse the name.
                local = scope
                    .DescendantNodes()
                    .OfType<LocalDeclarationStatementSyntax>()
                    .LastOrDefault(statement =>
                        statement.Declaration.Variables is [{ } variable]
                        && variable.Identifier.Text == name.Identifier.Text
                        && statement.SpanStart < call.SpanStart
                        && statement.Parent is { } block
                        && block.Span.Contains(call.Span)
                    )
                    ?.Declaration;
                creation = local?.Variables[0].Initializer?.Value as BaseObjectCreationExpressionSyntax;
            }
            if (creation is null)
                return "the order is not built with an object initializer in the same method";
            string? created = creation switch
            {
                ObjectCreationExpressionSyntax written => Simple(written.Type),
                _ when local is { Type.IsVar: false } => Simple(local.Type),
                _ => channel.Order,
            };
            if (created != channel.Order)
                return $"the order is {created}, not {channel.Order}";
            if (creation.ArgumentList is { Arguments.Count: > 0 } || creation.Initializer is not { } initializer)
                return "the order is not built with an object initializer";

            var properties = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            foreach (var expression in initializer.Expressions)
            {
                if (
                    expression is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax property } assignment
                    || !assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
                )
                    return "the order's initializer has an entry the migration does not translate";
                properties[property.Identifier.Text] = assignment.Right;
            }
            string? untranslated = Translate(channel, properties, creation, out var request);
            if (request is null)
                return untranslated;

            // Of the order, the call may read only its recipient's address and its reference.
            if (local is not null)
            {
                var variable = local.Variables[0];
                foreach (var use in Uses(variable, scope))
                {
                    if (use == order.Expression)
                        continue;
                    if (AddressRead(use, channel) is { } read)
                    {
                        planned[read] = SyntaxFactory
                            .ParseExpression(
                                $"{variable.Identifier.Text}.Recipient.{channel.NewRecipient}!.{channel.NewAddress}"
                            )
                            .WithTriviaFrom(read);
                        continue;
                    }
                    if (
                        use.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "SendersReference" } same
                        && same.Expression == use
                    )
                        continue;
                    return $"reads {variable.Identifier.Text} in a way the migration does not translate";
                }
            }
            if (result is not null)
            {
                foreach (var use in Uses(result, scope))
                {
                    if (
                        use.Parent is not MemberAccessExpressionSyntax { Name.Identifier.Text: "OrderId" } orderId
                        || orderId.Expression != use
                    )
                        return "uses the result other than its OrderId";
                    planned[orderId] = SyntaxFactory
                        .ParseExpression($"{result.Identifier.Text}.OrderChainId.ToString()")
                        .WithTriviaFrom(orderId);
                }
                if (
                    result.Parent is VariableDeclarationSyntax { Type: { IsVar: false } type }
                    && Simple(type) == channel.Response
                )
                    planned[type] = Replaced(type, NewResponse);
            }

            _requests[creation] = request;
            if (local is { Type.IsVar: false })
                planned[local.Type] = SyntaxFactory
                    .IdentifierName(New("NotificationOrderRequest"))
                    .WithTriviaFrom(local.Type);
            foreach (var (original, replacement) in planned)
                _replacements[original] = replacement;
            _calls.Add((call, scope, channel));
            if (
                scope switch
                {
                    MethodDeclarationSyntax method => method.Identifier.Text,
                    LocalFunctionStatementSyntax function => function.Identifier.Text,
                    _ => null,
                } is
                { } ordering
            )
            {
                if (!_ordering.TryGetValue(ordering, out var channels))
                    _ordering[ordering] = channels = [];
                channels.Add(channel);
            }
            return null;
        }

        // The order in v9, or why what v8 sent does not translate to it.
        private string? Translate(
            Channel channel,
            Dictionary<string, ExpressionSyntax> properties,
            SyntaxNode at,
            out Request? request
        )
        {
            request = null;
            if (properties.Keys.FirstOrDefault(name => !channel.Properties.Contains(name)) is { } unknown)
                return $"sets {unknown}, which the migration does not translate";
            if (
                !properties.TryGetValue("SendersReference", out var reference)
                || !properties.TryGetValue("Recipients", out var recipients)
            )
                return "the order has no Recipients or SendersReference";
            if (Recipients(recipients) is not { } written)
                return "the recipients are not written out in the order";
            if (written.Count != 1)
                return $"the order has {written.Count} recipients; {NewClient} takes one recipient per order";
            // An SMS recipient with an organization or a person has no place in the new recipient, which would send to
            // the number alone.
            if (
                written[0]
                    is not BaseObjectCreationExpressionSyntax
                    {
                        ArgumentList.Arguments: [{ NameColon: null } address],
                        Initializer: null,
                    } recipient
                || (recipient is ObjectCreationExpressionSyntax typed && Simple(typed.Type) != channel.Recipient)
            )
                return $"the recipient is not written as new {channel.Recipient}({(channel == _email ? "address" : "mobileNumber")})";
            if (properties.TryGetValue("RequestedSendTime", out var sendTime) && !IsNow(sendTime))
                return "sets RequestedSendTime to a time the migration does not translate";

            List<(string, ExpressionSyntax)> settings;
            if (channel == _email)
            {
                if (
                    !properties.TryGetValue("Subject", out var subject) || !properties.TryGetValue("Body", out var body)
                )
                    return "the order has no Subject or Body";
                settings = [("Subject", subject), ("Body", body)];
                if (properties.TryGetValue("ContentType", out var contentType))
                {
                    string? value =
                        contentType is LiteralExpressionSyntax literal
                        && literal.IsKind(SyntaxKind.StringLiteralExpression)
                            ? literal.Token.ValueText
                            : null;
                    if (string.Equals(value, "Html", StringComparison.OrdinalIgnoreCase))
                        settings.Add(("ContentType", Expression(New("EmailContentType") + ".Html")));
                    else if (!string.Equals(value, "Plain", StringComparison.OrdinalIgnoreCase))
                        return "sets ContentType to a value the migration does not translate";
                }
            }
            else
            {
                if (
                    !properties.TryGetValue("SenderNumber", out var sender)
                    || !properties.TryGetValue("Body", out var body)
                )
                    return "the order has no SenderNumber or Body";
                settings = [("Sender", sender), ("Body", body)];
            }
            request = new Request(
                channel,
                Indentation(at),
                [
                    ("IdempotencyId", Expression($"{Written("System.Guid", at)}.NewGuid().ToString()")),
                    ("SendersReference", reference),
                    // Altinn Notifications refuses a send time before it gets the order, and the app's own now is
                    // always earlier.
                    ("RequestedSendTime", Expression($"{Written("System.DateTime", at)}.UtcNow.AddMinutes(1)")),
                ],
                address.Expression,
                settings
            );
            return null;
        }

        // The recipients of an order as written in it. A list built from other recipients can hold more.
        private static List<ExpressionSyntax>? Recipients(ExpressionSyntax recipients) =>
            recipients switch
            {
                CollectionExpressionSyntax collection
                    when collection.Elements.All(element => element is ExpressionElementSyntax) =>
                [
                    .. collection.Elements.Cast<ExpressionElementSyntax>().Select(element => element.Expression),
                ],
                BaseObjectCreationExpressionSyntax { Initializer: { } list } creation
                    when list.IsKind(SyntaxKind.CollectionInitializerExpression)
                        && creation.ArgumentList is not { Arguments.Count: > 0 } => [.. list.Expressions],
                ArrayCreationExpressionSyntax { Initializer: { } list } => [.. list.Expressions],
                ImplicitArrayCreationExpressionSyntax { Initializer: var list } => [.. list.Expressions],
                _ => null,
            };

        private static bool IsNow(ExpressionSyntax expression) =>
            expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Now" or "UtcNow" } access
            && access.Expression.ToString() is "DateTime" or "System.DateTime";

        // order.Recipients[0].EmailAddress, or MobileNumber, from the outer access.
        private static MemberAccessExpressionSyntax? AddressRead(IdentifierNameSyntax use, Channel channel) =>
            use.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "Recipients" } recipients
            && recipients.Expression == use
            && recipients.Parent
                is ElementAccessExpressionSyntax
                {
                    ArgumentList.Arguments: [{ Expression: LiteralExpressionSyntax { Token.ValueText: "0" } }],
                } element
            && element.Parent is MemberAccessExpressionSyntax read
            && read.Expression == element
            && read.Name.Identifier.Text == channel.Address
                ? read
                : null;

        // Renames the exception in the catches of a try. A catch of one channel where the try orders both, or after
        // another catch that becomes the same, is left to a person. One that reads the message is changed and reported,
        // as is one that may now catch the other channel too.
        private void PlanCatches(TryStatementSyntax tried, bool both)
        {
            if (!_tries.Add(tried))
                return;
            var channels = OrderedIn(tried.Block);
            bool caught = false;
            foreach (var clause in tried.Catches)
            {
                if (
                    clause.Declaration?.Type is not { } type
                    || Simple(type) is not { } exception
                    || (exception != NewException && !_channels.Any(channel => channel.Exception == exception))
                )
                    continue;
                if (channels.Count > 1 && exception != NewException)
                {
                    Block(clause, $"catch ({exception}) would catch both channels' failures", exception);
                    continue;
                }
                if (caught)
                {
                    Block(clause, $"an earlier catch in the same try also becomes catch ({NewException})", exception);
                    continue;
                }
                caught = clause.Filter is null;
                if (exception == NewException)
                    continue;

                _replacements[type] = Replaced(type, NewException);
                // A try can reach orders this file does not show, through a method of another file or a lambda.
                if (both || !channels.Any(channel => channel.Exception == exception))
                    _channelChecks.Add((clause, exception));
                if (clause.Filter is not null || ReadsMessage(clause))
                    _messageChecks.Add((clause, exception));
            }
        }

        private static bool ReadsMessage(CatchClauseSyntax clause)
        {
            string variable = clause.Declaration?.Identifier.Text ?? "";
            return variable.Length > 0
                && clause
                    .Block.DescendantNodes()
                    .Any(node =>
                        node switch
                        {
                            MemberAccessExpressionSyntax
                            {
                                Name.Identifier.Text: "Message",
                                Expression: IdentifierNameSyntax target
                            } => target.Identifier.Text == variable,
                            ConditionalAccessExpressionSyntax { Expression: IdentifierNameSyntax target } conditional =>
                                target.Identifier.Text == variable
                                    && conditional
                                        .WhenNotNull.DescendantNodesAndSelf()
                                        .OfType<MemberBindingExpressionSyntax>()
                                        .FirstOrDefault()
                                        ?.Name.Identifier.Text == "Message",
                            _ => false,
                        }
                    );
        }

        // The channels a block orders through, by a client or by a method of the file that orders.
        private HashSet<Channel> OrderedIn(BlockSyntax block)
        {
            var channels = new HashSet<Channel>();
            foreach (var call in block.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Ordered(call) is var (_, channel))
                    channels.Add(channel);
                else if (
                    Receiver(call.Expression) is { } callee
                    && _ordering.TryGetValue(callee.Identifier.Text, out var through)
                )
                    channels.UnionWith(through);
            }
            return channels;
        }

        private CompilationUnitSyntax Apply()
        {
            // The orders are written last, so that what is planned inside their values, such as a read of an earlier
            // order's result, is in their text.
            foreach (var (creation, request) in _requests)
                _replacements[creation] = SyntaxFactory.ParseExpression(Format(request)).WithTriviaFrom(creation);
            var root = _file.Root.ReplaceNodes(_replacements.Keys, (original, _) => _replacements[original]);

            // v9 has no types in the namespaces of the old models. When the new models are needed, the first import of
            // an old one becomes their import, which keeps the directives in their order.
            var imports = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(d => d.Alias is null).ToList();
            var old = imports.Where(directive => Imports(directive).Any(IsOldNamespace)).ToList();
            bool needed = _calls.Count > 0 && !imports.Any(directive => Imports(directive).Contains(Future));
            root = root.TrackNodes(old);
            root = RemoveImports(root, needed ? old.Skip(1) : old);
            if (needed && old.Count > 0 && root.GetCurrentNode(old[0]) is { Name: { } name } first)
            {
                root = root.ReplaceNode(first, first.WithName(SyntaxFactory.ParseName(Future).WithTriviaFrom(name)));
                needed = false;
            }
            if (needed)
            {
                var directive = SyntaxFactory
                    .UsingDirective(SyntaxFactory.ParseName(Future))
                    .NormalizeWhitespace()
                    .WithTrailingTrivia(SyntaxFactory.EndOfLine(_newLine));
                // Without other usings it goes first, after what heads the file, such as a #define, which must be first.
                root =
                    root.Usings.Count > 0
                        ? root.InsertNodesAfter(root.Usings.Last(), [directive])
                        : root.WithoutLeadingTrivia()
                            .WithUsings([directive.WithLeadingTrivia(root.GetLeadingTrivia())]);
            }
            return root;
        }

        // Removes each directive with its line. A comment or preprocessor directive before it, or a comment after it on
        // its line, goes to what follows.
        private static CompilationUnitSyntax RemoveImports(
            CompilationUnitSyntax tracked,
            IEnumerable<UsingDirectiveSyntax> directives
        )
        {
            foreach (var directive in directives)
            {
                var current =
                    tracked.GetCurrentNode(directive) ?? throw new InvalidOperationException("Lost a using directive.");
                var leading = current.GetLeadingTrivia();
                var trailing = current.GetTrailingTrivia();
                bool keepsLeading = leading.Any(trivia =>
                    trivia.Kind() is not (SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia)
                );
                bool keepsTrailing = trailing.Any(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia));
                var options = SyntaxRemoveOptions.KeepNoTrivia;
                if (keepsLeading || keepsTrailing)
                {
                    tracked = tracked.ReplaceNode(
                        current,
                        current
                            .WithLeadingTrivia(keepsLeading ? leading : default)
                            .WithTrailingTrivia(
                                keepsTrailing
                                    ? trailing.Where(trivia => !trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                                    : default
                            )
                    );
                    current =
                        tracked.GetCurrentNode(directive)
                        ?? throw new InvalidOperationException("Lost a using directive.");
                    options = SyntaxRemoveOptions.KeepExteriorTrivia;
                }
                tracked = tracked.RemoveNode(current, options) ?? tracked;
            }
            return tracked;
        }

        private string Format(Request request)
        {
            var text = new StringBuilder();
            void Write(int depth, string line) =>
                text.Append(request.Indent).Append(' ', 4 * depth).Append(line).Append(_newLine);

            text.Append("new ").Append(New("NotificationOrderRequest")).Append(_newLine);
            Write(0, "{");
            foreach (var (name, value) in request.Order)
                Write(1, $"{name} = {Render(value)},");
            Write(1, $"Recipient = new {New("NotificationRecipient")}");
            Write(1, "{");
            Write(2, $"{request.Channel.NewRecipient} = new {New(request.Channel.NewRecipient)}");
            Write(2, "{");
            Write(3, $"{request.Channel.NewAddress} = {Render(request.Address)},");
            Write(3, $"Settings = new {New(request.Channel.Settings)}");
            Write(3, "{");
            foreach (var (name, value) in request.Settings)
                Write(4, $"{name} = {Render(value)},");
            Write(3, "},");
            Write(2, "},");
            Write(1, "},");
            text.Append(request.Indent).Append('}');
            return text.ToString();
        }

        // A value moved into the new order, with what is planned inside it.
        private string Render(ExpressionSyntax value)
        {
            if (_replacements.TryGetValue(value, out var whole))
                return whole.ToString();
            var inside = _replacements
                .Keys.Where(key => key != value && value.Span.Contains(key.Span) && value.SyntaxTree == key.SyntaxTree)
                .ToList();
            return inside.Count == 0
                ? value.ToString()
                : value.ReplaceNodes(inside, (original, _) => _replacements[original]).ToString();
        }

        private bool IsLibraryType(SyntaxNode name, string fullName) =>
            _file.Semantics is { } semantics
                ? semantics.GetTypeInfo(name).Type is { } type
                    && type.ToDisplayString() == fullName
                    && AppLibrary.Declares(type)
                : name is TypeSyntax written && _names.Refers(written, fullName);

        private Channel? ChannelOf(TypeSyntax type)
        {
            var written = type is NullableTypeSyntax nullable ? nullable.ElementType : type;
            return _channels.FirstOrDefault(channel =>
                Simple(written) == channel.Client && IsLibraryType(written, Features + "." + channel.Client)
            );
        }

        // A type of the new models by its name, which the file imports, unless the app has a type of that name.
        private string New(string type) => _names.Declares(type) ? $"global::{Future}.{type}" : type;

        private string Written(string fullName, SyntaxNode at) =>
            TypeNames.Written(fullName, at, _file.Semantics, _names).ToString();

        // An old model type as the new one. The new models are in another namespace, so a qualified name is replaced
        // whole.
        private TypeSyntax Replaced(TypeSyntax type, string name) =>
            type is SimpleNameSyntax
                ? SyntaxFactory.IdentifierName(New(name)).WithTriviaFrom(type)
                : SyntaxFactory.ParseTypeName($"{Future}.{name}").WithTriviaFrom(type);

        // The types of the fields, properties and parameters of a file, with the names they declare.
        private static IEnumerable<(TypeSyntax Type, IEnumerable<string> Names)> Declared(CompilationUnitSyntax root) =>
            root.DescendantNodes()
                .SelectMany(node =>
                    node switch
                    {
                        ParameterSyntax { Type: { } type } parameter => [(type, [parameter.Identifier.Text])],
                        FieldDeclarationSyntax field =>
                        [
                            (
                                field.Declaration.Type,
                                field.Declaration.Variables.Select(variable => variable.Identifier.Text)
                            ),
                        ],
                        PropertyDeclarationSyntax property => [(property.Type, [property.Identifier.Text])],
                        _ => Array.Empty<(TypeSyntax, IEnumerable<string>)>(),
                    }
                );

        // A type renamed, with what is written before it and around it.
        private static TypeSyntax Renamed(TypeSyntax type, string name) =>
            type switch
            {
                NullableTypeSyntax nullable => nullable.WithElementType(Renamed(nullable.ElementType, name)),
                QualifiedNameSyntax qualified => qualified.WithRight(
                    SyntaxFactory.IdentifierName(name).WithTriviaFrom(qualified.Right)
                ),
                AliasQualifiedNameSyntax alias => alias.WithName(
                    SyntaxFactory.IdentifierName(name).WithTriviaFrom(alias.Name)
                ),
                _ => SyntaxFactory.IdentifierName(name).WithTriviaFrom(type),
            };

        // Reads of a local after it is declared, in the block that declares it.
        private static IEnumerable<IdentifierNameSyntax> Uses(VariableDeclaratorSyntax declarator, SyntaxNode scope) =>
            (declarator.Parent?.Parent?.Parent ?? scope)
                .DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name =>
                    name.Identifier.Text == declarator.Identifier.Text
                    && !(name.Parent is MemberAccessExpressionSyntax access && access.Name == name)
                    && name.SpanStart > declarator.Span.End
                );

        // The namespaces a using directive may import: one inside a namespace may name it from there.
        private static IEnumerable<string> Imports(UsingDirectiveSyntax directive)
        {
            if (directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) || directive.Name is null)
                yield break;
            string imported = Dotted(directive.Name);
            yield return imported;
            var enclosing = directive
                .Ancestors()
                .OfType<BaseNamespaceDeclarationSyntax>()
                .Reverse()
                .SelectMany(declaration => Dotted(declaration.Name).Split('.'))
                .ToList();
            for (int count = enclosing.Count; count > 0; count--)
                yield return string.Join('.', enclosing.Take(count)) + "." + imported;
        }

        private static bool IsOldNamespace(string imported) => _channels.Any(channel => channel.Models == imported);

        private static string Dotted(NameSyntax name) =>
            string.Concat(name.ToString().Where(character => !char.IsWhiteSpace(character)));

        private static ExpressionSyntax Expression(string text) => SyntaxFactory.ParseExpression(text);

        // The name a call is made through: name or this.name.
        private static IdentifierNameSyntax? Receiver(ExpressionSyntax expression) =>
            expression switch
            {
                IdentifierNameSyntax name => name,
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax name } =>
                    name,
                _ => null,
            };

        private static string? Simple(TypeSyntax type) =>
            type switch
            {
                SimpleNameSyntax name => name.Identifier.Text,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
                NullableTypeSyntax nullable => Simple(nullable.ElementType),
                _ => null,
            };

        // The leading whitespace of the line the statement with the node starts on.
        private static string Indentation(SyntaxNode node)
        {
            var statement = node.FirstAncestorOrSelf<StatementSyntax>() ?? node;
            string line = statement.SyntaxTree.GetText().Lines.GetLineFromPosition(statement.SpanStart).ToString();
            return line[..(line.Length - line.TrimStart().Length)];
        }

        private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    }

    /// <summary>A v9 order: its own values, its recipient's address and the settings of its channel.</summary>
    private sealed record Request(
        Channel Channel,
        string Indent,
        List<(string Name, ExpressionSyntax Value)> Order,
        ExpressionSyntax Address,
        List<(string Name, ExpressionSyntax Value)> Settings
    );
}
