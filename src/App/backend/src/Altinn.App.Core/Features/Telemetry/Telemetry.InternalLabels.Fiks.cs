namespace Altinn.App.Core.Features;

partial class Telemetry
{
    // Fiks IO is a messaging system, so its spans, metrics and logs use the OpenTelemetry messaging semantic
    // conventions' attributes: https://opentelemetry.io/docs/specs/semconv/messaging/. Only what the conventions
    // don't cover is named altinn.fiks.*, in Labels.
    internal static partial class InternalLabels
    {
        /// <summary>The messaging system, <c>fiks_io</c> for Fiks IO.</summary>
        internal const string MessagingSystemName = "messaging.system.name";

        /// <summary>The kind of messaging operation, such as <c>send</c> or <c>process</c>.</summary>
        internal const string MessagingOperationType = "messaging.operation.type";

        /// <summary>The messaging system's own name for the operation.</summary>
        internal const string MessagingOperationName = "messaging.operation.name";

        /// <summary>Where a message goes: for Fiks IO, the recipient's account ID.</summary>
        internal const string MessagingDestinationName = "messaging.destination.name";

        /// <summary>The ID the messaging system gave a message: for Fiks IO, its <c>meldingId</c>.</summary>
        internal const string MessagingMessageId = "messaging.message.id";

        /// <summary>
        /// The conversation a message belongs to: for Fiks IO, the correlation ID (<c>klientKorrelasjonsId</c>)
        /// that every reply carries back. For Fiks Arkiv it is the service task's reply address.
        /// </summary>
        internal const string MessagingMessageConversationId = "messaging.message.conversation_id";

        /// <summary>The consumer tag RabbitMQ assigns to a subscription.</summary>
        internal const string FiksConsumerTag = "altinn.fiks.consumer.tag";

        /// <summary>Time until the next subscription or forwarding attempt.</summary>
        internal const string FiksRetryDelay = "altinn.fiks.retry.delay";

        /// <summary>Time spent retrying the current delivery.</summary>
        internal const string FiksMessageHeldFor = "altinn.fiks.message.held_for";

        /// <summary>How many payloads (files) a Fiks IO message carries.</summary>
        internal const string FiksMessagePayloadsCount = "altinn.fiks.message.payloads.count";

        /// <summary>How many documents a Fiks Arkiv archive record describes.</summary>
        internal const string FiksArkivDocumentsCount = "altinn.fiks.arkiv.documents.count";
    }
}
