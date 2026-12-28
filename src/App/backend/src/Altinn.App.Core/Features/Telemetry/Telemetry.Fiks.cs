using System.Diagnostics;
using System.Text.Json;
using Altinn.App.Core.Features.Process;
using Altinn.Platform.Storage.Interface.Models;
using static Altinn.App.Core.Features.Telemetry.Fiks;

namespace Altinn.App.Core.Features;

// Fiks IO follows the OpenTelemetry messaging semantic conventions: https://opentelemetry.io/docs/specs/semconv/messaging/
// A send is a CLIENT span, since Fiks IO messages carry no trace context that a receiver could link to, and a processed
// message a CONSUMER span. Both are named after the operation alone, since the destination is a Fiks account ID. Their
// metrics are the conventions' messaging.* metrics.
partial class Telemetry
{
    private void InitFiks(InitContext context)
    {
        InitMetricCounter(
            context,
            MetricNameSentMessages,
            "{message}",
            "Number of messages producer attempted to send to the broker."
        );
        InitMetricCounter(
            context,
            MetricNameConsumedMessages,
            "{message}",
            "Number of messages that were delivered to the application."
        );
        InitMetricHistogram(
            context,
            MetricNameProcessDuration,
            "Duration of processing operation.",
            ProcessDurationBuckets
        );
    }

    /// <summary>
    /// Starts the CLIENT span of a Fiks IO send. Set the message ID with <see cref="SetFiksMessageId"/> when Fiks IO
    /// has accepted the message.
    /// </summary>
    internal Activity? StartSendFiksActivity(
        Guid fiksRecipient,
        string fiksMessageType,
        Guid sendersReference,
        Guid? inReplyToMessage,
        string? correlationId
    )
    {
        var tags = new TagList
        {
            { InternalLabels.MessagingSystemName, MessagingSystem },
            { InternalLabels.MessagingOperationType, OperationTypeSend },
            { InternalLabels.MessagingOperationName, OperationNameSend },
            { InternalLabels.MessagingDestinationName, fiksRecipient.ToString() },
            { Labels.FiksMessageType, fiksMessageType },
            { Labels.FiksSendersReference, sendersReference.ToString() },
        };
        if (inReplyToMessage is not null)
            tags.Add(Labels.FiksInReplyToMessage, inReplyToMessage.Value.ToString());
        if (!string.IsNullOrEmpty(correlationId))
            tags.Add(InternalLabels.MessagingMessageConversationId, correlationId);

        return LibraryActivitySource.StartActivity(
            OperationNameSend,
            ActivityKind.Client,
            default(ActivityContext),
            tags
        );
    }

    internal static void SetFiksMessageId(Activity? activity, Guid messageId) =>
        activity?.SetTag(InternalLabels.MessagingMessageId, messageId.ToString());

    internal Activity? StartGenerateAndSendFiksActivity(string taskId, Instance instance, string fiksMessageType)
    {
        var activity = LibraryActivitySource.StartActivity("fiks.generate_and_send");
        activity?.SetInstanceId(instance);
        activity?.AddTag(Labels.TaskId, taskId);
        activity?.AddTag(Labels.FiksMessageType, fiksMessageType);

        return activity;
    }

    /// <summary>
    /// Starts the CONSUMER span that processes one received Fiks IO message. It is the entry span of that unit of
    /// work, so it is a root span: never a child of whatever is current on the subscription's thread.
    /// </summary>
    internal Activity? StartProcessFiksActivity(
        Guid fiksRecipient,
        Guid fiksSender,
        Guid fiksMessageId,
        string fiksMessageType,
        Guid? sendersReference,
        Guid? inReplyToMessage,
        string? correlationId
    )
    {
        var tags = new TagList
        {
            { InternalLabels.MessagingSystemName, MessagingSystem },
            { InternalLabels.MessagingOperationType, OperationTypeProcess },
            { InternalLabels.MessagingOperationName, OperationNameProcess },
            { InternalLabels.MessagingDestinationName, fiksRecipient.ToString() },
            { InternalLabels.MessagingMessageId, fiksMessageId.ToString() },
            { Labels.FiksMessageType, fiksMessageType },
            { Labels.FiksMessageSender, fiksSender.ToString() },
        };
        if (sendersReference is not null)
            tags.Add(Labels.FiksSendersReference, sendersReference.Value.ToString());
        if (inReplyToMessage is not null)
            tags.Add(Labels.FiksInReplyToMessage, inReplyToMessage.Value.ToString());
        if (!string.IsNullOrEmpty(correlationId))
            tags.Add(InternalLabels.MessagingMessageConversationId, correlationId);

        // StartActivity takes Activity.Current as the parent when it is given no parent context, so clear it. The
        // caller is an async method, so the change doesn't reach the subscription's own context.
        Activity? ambient = Activity.Current;
        Activity.Current = null;
        Activity? activity = LibraryActivitySource.StartActivity(
            OperationNameProcess,
            ActivityKind.Consumer,
            default(ActivityContext),
            tags
        );
        if (activity is null)
            Activity.Current = ambient;

        return activity;
    }

    /// <summary>Counts a Fiks IO send, with <paramref name="errorType"/> when it failed.</summary>
    internal void RecordFiksMessageSent(string? errorType) =>
        _counters[MetricNameSentMessages].Add(1, MetricTags(OperationNameSend, errorType));

    /// <summary>
    /// Counts a received Fiks IO message and records how long processing it took, from
    /// <paramref name="startTimestamp"/> (a <see cref="Stopwatch.GetTimestamp"/>), with <paramref name="errorType"/>
    /// when processing failed.
    /// </summary>
    internal void RecordFiksMessageProcessed(long startTimestamp, string? errorType)
    {
        TagList tags = MetricTags(OperationNameProcess, errorType);
        _counters[MetricNameConsumedMessages].Add(1, tags);
        _histograms[MetricNameProcessDuration].Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds, tags);
    }

    private static TagList MetricTags(string operationName, string? errorType)
    {
        var tags = new TagList
        {
            { InternalLabels.MessagingSystemName, MessagingSystem },
            { InternalLabels.MessagingOperationName, operationName },
        };
        if (errorType is not null)
            tags.Add(InternalLabels.ErrorType, errorType);
        return tags;
    }

    internal static class Fiks
    {
        internal const string MetricNameSentMessages = "messaging.client.sent.messages";
        internal const string MetricNameConsumedMessages = "messaging.client.consumed.messages";
        internal const string MetricNameProcessDuration = "messaging.process.duration";

        /// <summary>The <c>messaging.system.name</c> of Fiks IO, which has no well-known value.</summary>
        internal const string MessagingSystem = "fiks_io";

        internal const string OperationTypeSend = "send";
        internal const string OperationNameSend = "send";
        internal const string OperationTypeProcess = "process";
        internal const string OperationNameProcess = "process";

        /// <summary>
        /// <c>error.type</c> of a received message whose correlation ID is missing or unreadable, so nothing can tell
        /// which service task is waiting for it.
        /// </summary>
        internal const string ErrorTypeNoConversationId = "no_conversation_id";

        /// <summary>The semantic conventions' advisory buckets for <c>messaging.process.duration</c>.</summary>
        internal static readonly IReadOnlyList<double> ProcessDurationBuckets =
        [
            0.005,
            0.01,
            0.025,
            0.05,
            0.075,
            0.1,
            0.25,
            0.5,
            0.75,
            1,
            2.5,
            5,
            7.5,
            10,
        ];

        /// <summary>The <c>error.type</c> of a failure: the exception's fully qualified type name.</summary>
        internal static string ErrorType(Exception exception) =>
            exception.GetType().FullName ?? exception.GetType().Name;

        /// <summary>
        /// The <c>error.type</c> of a message the service task's reply address did not take, such as <c>late</c> or
        /// <c>engine_unavailable</c>.
        /// </summary>
        internal static string ErrorType(ServiceTaskReplyForwardOutcome outcome) =>
            JsonNamingPolicy.SnakeCaseLower.ConvertName(outcome.ToString());
    }
}
