using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using static Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration.NotificationClientMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string NotificationSummary(string code) =>
        code switch
        {
            "csharp.rewrite.notifications.moveOrders" =>
                $"Moved email and SMS notifications from {EmailClient} and {SmsClient} to {NewClient}, which uses "
                    + "POST /future/orders. Each order gets a new IdempotencyId, so every call sends, as before. When "
                    + "you move the code to a v9 hook, use the hook's context.StepId instead, so a retried hook "
                    + "sends only once. Each order asks to be sent a minute after the call, because Altinn "
                    + "Notifications refuses a send time that has passed. Rewrites:",
            "csharp.rewrite.notifications.portOrders" =>
                $"These files still order notifications through {EmailClient} or {SmsClient}, which v9 does not "
                    + "have, so they do not compile. They are left unchanged. Move every order in them to "
                    + $"{NewClient}, with one NotificationOrderRequest per recipient: "
                    + V9MigrationDocs.Notifications,
            "csharp.rewrite.notifications.checkMessage" =>
                $"These catch blocks now catch {NewException}. They test the exception's message or filter on it, "
                    + "and the message has a different format (for example StatusCode=404 instead of NotFound). "
                    + "Check that the condition still matches:",
            "csharp.rewrite.notifications.checkChannels" =>
                $"These catch blocks now catch {NewException}, which email and SMS orders both throw. In v8 each "
                    + "caught only one channel's failures. Check that each should catch both:",
            "csharp.rewrite.notifications.removeReferences" =>
                "These references to the old notification clients, their models or their exceptions remain. v9 "
                    + $"does not have these types or their namespaces, so the code does not compile. Remove them; "
                    + $"{NewClient} throws {NewException}:",
            _ => throw new InvalidDataException($"Unknown notification change {code}."),
        };

    private static string NotificationReason(NotificationBlocker blocker) =>
        blocker switch
        {
            NotificationBlocker.ExposedClient => "other code can reach the client and order through it",
            NotificationBlocker.PartialClass => "the class is partial, and its other parts may order",
            NotificationBlocker.ClientEscapes data => $"uses {data.Name} other than to order",
            NotificationBlocker.NestedOrder => "is inside another order's values",
            NotificationBlocker.MixedChannels data => $"catch ({data.Exception}) would catch both channels' failures",
            NotificationBlocker.OverlappingCatches =>
                $"an earlier catch in the same try also becomes catch ({NewException})",
            NotificationBlocker.EmailRecipientShape => "the recipient is not written as new EmailRecipient(address)",
            NotificationBlocker.SmsRecipientShape => "the recipient is not written as new SmsRecipient(mobileNumber)",
            NotificationBlocker.OrderArguments => "the call does not pass an order and a cancellation token",
            NotificationBlocker.OutsideMethod => "the call is not inside a method",
            NotificationBlocker.IndirectAwait => "the call is not awaited directly",
            NotificationBlocker.UnsupportedResultUse => "the result is used in a way the migration does not follow",
            NotificationBlocker.NonLocalOrder => "the order is not built with an object initializer in the same method",
            NotificationBlocker.MissingInitializer => "the order is not built with an object initializer",
            NotificationBlocker.UnsupportedInitializer =>
                "the order's initializer has an entry the migration does not translate",
            NotificationBlocker.ReadBeyondOrderId => "uses the result other than its OrderId",
            NotificationBlocker.MissingRecipientsOrReference => "the order has no Recipients or SendersReference",
            NotificationBlocker.SendTime => "sets RequestedSendTime to a time the migration does not translate",
            NotificationBlocker.MissingSubjectOrBody => "the order has no Subject or Body",
            NotificationBlocker.ContentType => "sets ContentType to a value the migration does not translate",
            NotificationBlocker.MissingSenderOrBody => "the order has no SenderNumber or Body",
            NotificationBlocker.NonLocalRecipients => "the recipients are not written out in the order",
            NotificationBlocker.Argument data =>
                $"the call names an argument {data.Name} the migration does not translate",
            NotificationBlocker.OrderType data => $"the order is {data.Actual}, not {data.Expected}",
            NotificationBlocker.OrderRead data => $"reads {data.Name} in a way the migration does not translate",
            NotificationBlocker.Property data => $"sets {data.Name}, which the migration does not translate",
            NotificationBlocker.RecipientCount data =>
                $"the order has {data.Count} recipients; {NewClient} takes one recipient per order",
            _ => throw new InvalidDataException($"Unknown notification blocker {blocker.GetType().Name}."),
        };
}
