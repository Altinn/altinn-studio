using Altinn.App.Core.Models.Notifications.Email;

namespace Altinn.App.Core.Features;

/// <summary>
/// Client for managing Altinn email notifications
/// </summary>
/// <remarks>
/// Obsolete: this client calls <c>POST /notifications/api/v1/orders/email</c>, which Altinn Notifications is removing.
/// Use <see cref="INotificationOrderClient"/> instead.
/// </remarks>
[Obsolete(
    $"Use {nameof(INotificationOrderClient)} instead. This client calls the deprecated Altinn Notifications endpoint POST /orders/email, which is being removed."
)]
public interface IEmailNotificationClient
{
    /// <summary>
    /// Orders a new email notification
    /// </summary>
    /// <param name="emailNotification"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>The id of the email notification order</returns>
    /// <exception cref="EmailNotificationException"></exception>
    Task<EmailOrderResponse> Order(EmailNotification emailNotification, CancellationToken cancellationToken);
}
