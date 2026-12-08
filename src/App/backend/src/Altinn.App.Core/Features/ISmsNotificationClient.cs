using Altinn.App.Core.Models.Notifications.Sms;

namespace Altinn.App.Core.Features;

/// <summary>
/// Client for managing Altinn SMS notifications
/// </summary>
/// <remarks>
/// Obsolete: this client calls <c>POST /notifications/api/v1/orders/sms</c>, which Altinn Notifications is removing.
/// Use <see cref="INotificationOrderClient"/> instead.
/// </remarks>
[Obsolete(
    $"Use {nameof(INotificationOrderClient)} instead. This client calls the deprecated Altinn Notifications endpoint POST /orders/sms, which is being removed."
)]
public interface ISmsNotificationClient
{
    /// <summary>
    /// Orders a new SMS notification
    /// </summary>
    /// <param name="smsNotification"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    /// <exception cref="SmsNotificationException"></exception>
    Task<SmsOrderResponse> Order(SmsNotification smsNotification, CancellationToken cancellationToken);
}
