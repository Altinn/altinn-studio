using System.Net;
using Altinn.App.Core.Features.Notifications;
using Altinn.App.Core.Features.Notifications.Future;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Checks that a notification ordered through Altinn Notifications reached its recipient. Notifications accepts an
/// order long before it knows whether the email or SMS arrived, and never tells the sender, so this step reads the
/// shipment until it has a final status. It follows the step that placed the order in the same workflow, which
/// records the shipment in the workflow state with <see cref="Models.WorkflowCallbackStateCarry.RecordNotificationShipment"/>.
/// Today that is <see cref="NotifyInstanceOwnerOnInstantiation"/>.
/// </summary>
/// <remarks>
/// A notification that was not delivered fails this step permanently, which the admin panel shows as a failed
/// auxiliary workflow. Retrying it only reads the same status again: the operator follows up with the recipient.
/// </remarks>
internal sealed class AwaitNotificationDelivery : IWorkflowEngineCommand
{
    public static string Key => "AwaitNotificationDelivery";

    /// <summary>
    /// How far ahead of the order its send time may lie for the check to wait for it. The wait counts against
    /// <see cref="WaitBudget"/>, so a notification scheduled further out is sent but not checked.
    /// </summary>
    internal static readonly TimeSpan MaxWaitForSendTime = TimeSpan.FromDays(1);

    /// <summary>
    /// Notifications gives every email and SMS a final status within 48 hours of its send time, and holds a
    /// daytime-only SMS ordered in the evening until morning, so a status can take up to 64 hours. With
    /// <see cref="MaxWaitForSendTime"/> ahead of it, running out of this budget means Notifications never finished.
    /// </summary>
    internal static readonly TimeSpan WaitBudget = TimeSpan.FromDays(4);

    /// <summary>
    /// How long one read of the shipment may take, and less when the engine's deadline for this attempt is nearer
    /// (see <see cref="AnswerMargin"/>). A hung read is then answered with a deferral under <see cref="WaitBudget"/>
    /// instead of timing the step out, which the engine would retry under its own policy.
    /// </summary>
    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The most time kept back before the engine's deadline for this attempt, to answer the callback after a read gives
    /// up. Never more than a quarter of the time left, so a short deadline still leaves most of it for the read.
    /// </summary>
    internal static readonly TimeSpan AnswerMargin = TimeSpan.FromSeconds(5);

    private readonly INotificationShipmentClient _shipmentClient;
    private readonly INotificationService _notificationService;
    private readonly ILogger<AwaitNotificationDelivery> _logger;
    private readonly TimeProvider _timeProvider;

    public AwaitNotificationDelivery(
        INotificationShipmentClient shipmentClient,
        INotificationService notificationService,
        ILogger<AwaitNotificationDelivery> logger,
        TimeProvider? timeProvider = null
    )
    {
        _shipmentClient = shipmentClient;
        _notificationService = notificationService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string GetKey() => Key;

    public ProcessStepOptions? DefaultStepOptions => new() { WaitBudget = WaitBudget };

    public async Task<WorkflowEngineCommandResult> Execute(WorkflowEngineCommandContext context)
    {
        string instanceId = context.InstanceDataMutator.Instance.Id;
        if (context.StateCarry.NotificationShipment is not { } shipment)
        {
            // An app that replaced the notification service sends its own way and leaves nothing to check. The built-in
            // service always records its order, so without one the step before ran on an earlier version of the app.
            if (_notificationService is NotificationService)
            {
                _logger.LogWarning(
                    "No notification order was recorded for instance {InstanceId}, so its delivery is not checked. The step that sent it ran on a version of the app that does not record its order.",
                    instanceId
                );
            }

            return new SuccessfulWorkflowEngineCommandResult();
        }

        TimeSpan untilSendTime = shipment.RequestedSendTime - _timeProvider.GetUtcNow();
        if (untilSendTime > TimeSpan.Zero)
        {
            if (context.Payload.DeferCount == 0 && untilSendTime > MaxWaitForSendTime)
            {
                _logger.LogInformation(
                    "Notification for instance {InstanceId} is scheduled for {RequestedSendTime}, too far ahead to check its delivery. Shipment: {ShipmentId}.",
                    instanceId,
                    shipment.RequestedSendTime,
                    shipment.ShipmentId
                );
                return new SuccessfulWorkflowEngineCommandResult();
            }

            // Before its send time a shipment's status says nothing about delivery.
            return new DeferredWorkflowEngineCommandResult
            {
                Delay = untilSendTime + TimeSpan.FromMinutes(1),
                Reason = "Waiting for the notification's requested send time",
            };
        }

        NotificationShipmentStatus status;
        try
        {
            using var readTimeout = new CancellationTokenSource(ReadTimeoutFor(context.Payload), _timeProvider);
            using var read = CancellationTokenSource.CreateLinkedTokenSource(
                context.CancellationToken,
                readTimeout.Token
            );
            status = await _shipmentClient.GetShipment(shipment.ShipmentId, read.Token);
        }
        catch (Exception ex) when (!context.CancellationToken.IsCancellationRequested)
        {
            return ReadFailed(ex, shipment.ShipmentId, instanceId, context.Payload);
        }

        string statuses = DescribeStatuses(status);
        switch (Assess(status))
        {
            case DeliveryOutcome.Delivered:
                _logger.Log(
                    AnyChannelFailed(status) ? LogLevel.Warning : LogLevel.Information,
                    "Notification for instance {InstanceId} was delivered. {Statuses}. Shipment: {ShipmentId}.",
                    instanceId,
                    statuses,
                    shipment.ShipmentId
                );
                return new SuccessfulWorkflowEngineCommandResult();

            case DeliveryOutcome.NotSent:
                _logger.Log(
                    AnyChannelFailed(status) ? LogLevel.Warning : LogLevel.Information,
                    "Notification for instance {InstanceId} was not sent. {Statuses}. Shipment: {ShipmentId}.",
                    instanceId,
                    statuses,
                    shipment.ShipmentId
                );
                return new SuccessfulWorkflowEngineCommandResult();

            case DeliveryOutcome.RecipientUnreachable:
                _logger.LogWarning(
                    "Notification for instance {InstanceId} could not be sent to the recipient. {Statuses}. Shipment: {ShipmentId}.",
                    instanceId,
                    statuses,
                    shipment.ShipmentId
                );
                return new SuccessfulWorkflowEngineCommandResult();

            case DeliveryOutcome.Failed:
            {
                string message = $"Notification not delivered. {statuses}. Shipment: {shipment.ShipmentId}.";
                _logger.LogError("{Message} Instance: {InstanceId}.", message, instanceId);
                return FailedWorkflowEngineCommandResult.Permanent(message);
            }

            default:
                if (context.Payload.IsFinalWaitCheck)
                {
                    string message =
                        $"Notification still not delivered when the check gave up. {statuses}. Shipment: {shipment.ShipmentId}.";
                    _logger.LogError("{Message} Instance: {InstanceId}.", message, instanceId);
                    return FailedWorkflowEngineCommandResult.Permanent(message);
                }

                return new DeferredWorkflowEngineCommandResult
                {
                    Delay = NextPollDelay(context.Payload.DeferCount),
                    Reason = $"Waiting for the notification to be delivered ({statuses})",
                };
        }
    }

    internal enum DeliveryOutcome
    {
        Pending,
        Delivered,
        NotSent,
        RecipientUnreachable,
        Failed,
    }

    /// <summary>
    /// What a shipment's status says about delivery. Delivery on one channel is enough, even when the other failed.
    /// A recipient who has reserved themselves against notifications, or who could not be identified, is not an
    /// error in the app or in Notifications.
    /// </summary>
    internal static DeliveryOutcome Assess(NotificationShipmentStatus status)
    {
        if (status.Status is "Order_Cancelled" or "Order_SendConditionNotMet")
        {
            return DeliveryOutcome.NotSent;
        }

        List<DeliveryOutcome> recipients = [.. status.Recipients.Select(r => AssessRecipient(r.Status))];
        if (recipients.Contains(DeliveryOutcome.Delivered))
        {
            return DeliveryOutcome.Delivered;
        }

        if (recipients.Count == 0 || recipients.Contains(DeliveryOutcome.Pending))
        {
            return status.Status == "Order_Failed" ? DeliveryOutcome.Failed : DeliveryOutcome.Pending;
        }

        // Every recipient is final and none got it. Notifications checks the send condition again before each email
        // and SMS, so a channel it dropped means the notification was no longer needed, whatever became of the other.
        if (recipients.Contains(DeliveryOutcome.NotSent))
        {
            return DeliveryOutcome.NotSent;
        }

        return recipients.All(r => r == DeliveryOutcome.RecipientUnreachable)
            ? DeliveryOutcome.RecipientUnreachable
            : DeliveryOutcome.Failed;
    }

    /// <summary>
    /// Whether a channel failed. The notification may still have reached the recipient another way, or not have been
    /// needed any more, but a failed channel says something about the address it went to.
    /// </summary>
    private static bool AnyChannelFailed(NotificationShipmentStatus status) =>
        status.Recipients.Any(r => AssessRecipient(r.Status) is DeliveryOutcome.Failed);

    /// <summary>
    /// What one recipient's status says. The final ones are those the shipment API itself treats as final: delivered,
    /// failed and dropped for the send condition. Any other, including one Notifications adds later, is still pending.
    /// A send that Notifications will try again is stored as new, not failed.
    /// </summary>
    private static DeliveryOutcome AssessRecipient(string status)
    {
        if (status.EndsWith("_Delivered", StringComparison.Ordinal))
        {
            return DeliveryOutcome.Delivered;
        }

        if (status.EndsWith("_SendConditionNotMet", StringComparison.Ordinal))
        {
            return DeliveryOutcome.NotSent;
        }

        if (
            status.EndsWith("_Failed_RecipientReserved", StringComparison.Ordinal)
            || status.EndsWith("_Failed_RecipientNotIdentified", StringComparison.Ordinal)
        )
        {
            return DeliveryOutcome.RecipientUnreachable;
        }

        return status.Contains("_Failed", StringComparison.Ordinal) ? DeliveryOutcome.Failed : DeliveryOutcome.Pending;
    }

    private TimeSpan ReadTimeoutFor(AppCallbackPayload payload)
    {
        if (payload.ExecutionDeadline is not { } deadline)
        {
            return ReadTimeout;
        }

        TimeSpan untilDeadline = deadline - _timeProvider.GetUtcNow();
        if (untilDeadline <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        TimeSpan margin = TimeSpan.FromTicks(Math.Min(AnswerMargin.Ticks, untilDeadline.Ticks / 4));
        TimeSpan readWindow = untilDeadline - margin;
        return readWindow < ReadTimeout ? readWindow : ReadTimeout;
    }

    /// <summary>
    /// What to do when the shipment could not be read. Every outcome stays inside <see cref="WaitBudget"/>: a read
    /// that may succeed later is waited out like a pending status, one that waiting does not fix fails at once, and
    /// the final check ends the wait either way.
    /// </summary>
    private WorkflowEngineCommandResult ReadFailed(
        Exception ex,
        Guid shipmentId,
        string instanceId,
        AppCallbackPayload payload
    )
    {
        if (payload.IsFinalWaitCheck)
        {
            string message =
                $"Notification delivery unknown: its status could not be read when the check gave up. Shipment: {shipmentId}.";
            _logger.LogError(ex, "{Message} Instance: {InstanceId}.", message, instanceId);
            return FailedWorkflowEngineCommandResult.Permanent(message);
        }

        if (ex is HttpRequestException { StatusCode: { } refused } && !IsTransient(refused))
        {
            string message =
                $"Altinn Notifications refused to read the notification's status ({(int)refused}). Shipment: {shipmentId}.";
            _logger.LogError(ex, "{Message} Instance: {InstanceId}.", message, instanceId);
            return FailedWorkflowEngineCommandResult.Permanent(message);
        }

        _logger.LogWarning(
            ex,
            "Could not read the status of notification shipment {ShipmentId} for instance {InstanceId}. Trying again later.",
            shipmentId,
            instanceId
        );
        return new DeferredWorkflowEngineCommandResult
        {
            Delay = NextPollDelay(payload.DeferCount),
            Reason = "Waiting for Altinn Notifications to answer",
        };
    }

    /// <summary>
    /// An answer that may change: a server error, a timeout or a request to slow down. Any other means the request
    /// itself is wrong, which waiting does not fix.
    /// </summary>
    private static bool IsTransient(HttpStatusCode code) =>
        (int)code >= 500 || code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

    /// <summary>
    /// Each channel's status for the operator, without the address or number it went to.
    /// </summary>
    private static string DescribeStatuses(NotificationShipmentStatus status) =>
        status.Recipients.Count == 0
            ? $"Order: {status.Status}"
            : string.Join(". ", status.Recipients.Select(r => $"{r.Type ?? "Recipient"}: {r.Status}"));

    /// <summary>
    /// Checks often while an email is likely to land within minutes, then backs off for an SMS held until daytime.
    /// </summary>
    private static TimeSpan NextPollDelay(int deferCount) =>
        deferCount switch
        {
            < 3 => TimeSpan.FromMinutes(1),
            < 8 => TimeSpan.FromMinutes(5),
            < 20 => TimeSpan.FromMinutes(30),
            _ => TimeSpan.FromHours(2),
        };
}
