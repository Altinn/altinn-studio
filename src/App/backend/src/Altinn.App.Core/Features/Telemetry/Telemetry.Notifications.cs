using System.Diagnostics;
using static Altinn.App.Core.Features.Telemetry.Notifications;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    private void InitNotifications(InitContext context)
    {
        InitMetricCounter(context, MetricNameOrder, "{order}", "Notification orders the app placed.");
        InitMetricCounter(context, MetricNameOrderCancel, "{cancellation}", "Notification orders the app cancelled.");
    }

    internal Activity? StartNotificationConditionTokenGenerateActivity(Guid instanceGuid)
    {
        var activity = LibraryActivitySource.StartActivity("notification.generate_condition_token");
        activity?.SetTag(InternalLabels.NotificationOrderId, instanceGuid);
        return activity;
    }

    internal Activity? StartNotificationConditionValidateActivity(Guid instanceGuid)
    {
        var activity = LibraryActivitySource.StartActivity("notification.validate_condition_code");
        activity?.SetTag(InternalLabels.NotificationOrderId, instanceGuid);
        return activity;
    }

    internal Activity? StartNotificationOrderActivity(OrderType type)
    {
        var activity = LibraryActivitySource.StartActivity("notification.order");
        activity?.SetTag(InternalLabels.NotificationType, Notifications.TagValue(type));
        return activity;
    }

    internal void RecordNotificationOrder(OrderType type, OrderResult result)
    {
        var tags = Outcome(failed: result == OrderResult.Error);
        tags.Add(InternalLabels.NotificationType, Notifications.TagValue(type));
        _counters[MetricNameOrder].Add(1, tags);
    }

    internal Activity? StartNotificationOrderCancelActivity(Guid orderId)
    {
        var activity = LibraryActivitySource.StartActivity("notification.cancel_order");
        activity?.SetTag(InternalLabels.NotificationOrderId, orderId);
        return activity;
    }

    internal void RecordNotificationOrderCancel(CancelResult result) =>
        _counters[MetricNameOrderCancel]
            .Add(
                1,
                result switch
                {
                    CancelResult.Success => default,
                    // The caller gave up, such as a request that was aborted, rather than the cancellation failing.
                    CancelResult.Cancelled => new TagList { { InternalLabels.ErrorType, ErrorTypeCancelled } },
                    _ => Outcome(failed: true),
                }
            );

    internal static class Notifications
    {
        internal static readonly string MetricNameOrder = Metrics.CreateLibName("notification.orders");
        internal static readonly string MetricNameOrderCancel = Metrics.CreateLibName(
            "notification.order_cancellations"
        );

        internal enum OrderResult
        {
            Success,
            Error,
        }

        internal enum OrderType
        {
            Future,
        }

        internal static string TagValue(OrderType type) =>
            type switch
            {
                OrderType.Future => "future",
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
            };

        internal enum CancelResult
        {
            Success,
            Error,
            Cancelled,
        }
    }
}
