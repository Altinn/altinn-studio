using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Models.Notifications.Order;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Features.Notifications.Order;

internal sealed class NotificationCancelClient : INotificationCancelClient
{
    private readonly HttpClient _httpClient;
    private readonly PlatformSettings _platformSettings;
    private readonly Telemetry? _telemetry;

    public NotificationCancelClient(
        ILogger<NotificationCancelClient> logger,
        HttpClient httpClient,
        IOptionsMonitor<PlatformSettings> platformSettings,
        Telemetry? telemetry = null
    )
    {
        _httpClient = httpClient;
        _platformSettings = platformSettings.CurrentValue;
        _telemetry = telemetry;
    }

    public async Task Cancel(Guid notificationOrderId, CancellationToken cancellationToken)
    {
        using var activity = _telemetry?.StartNotificationOrderCancelActivity(notificationOrderId);

        try
        {
            var uri = _platformSettings.ApiNotificationEndpoint.TrimEnd('/') + $"/orders/{notificationOrderId}/cancel";

            using var httpRequestMessage = new HttpRequestMessage(HttpMethod.Put, uri);
            httpRequestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var httpResponseMessage = await _httpClient.SendAsync(httpRequestMessage, cancellationToken);
            string? httpContent = null;
            try
            {
                httpContent = await httpResponseMessage.Content.ReadAsStringAsync(cancellationToken);
                if (httpResponseMessage.IsSuccessStatusCode is false)
                {
                    throw new HttpRequestException(
                        $"Got error status code for notification order cancellation: {(int)httpResponseMessage.StatusCode}"
                    );
                }

                _telemetry?.RecordNotificationOrderCancel(Telemetry.Notifications.CancelResult.Success);
            }
            catch (Exception e)
            {
                throw CancelFailed(
                    activity,
                    cancellationToken.IsCancellationRequested,
                    notificationOrderId,
                    e,
                    httpResponseMessage.StatusCode,
                    httpResponseMessage.ReasonPhrase,
                    httpContent
                );
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _telemetry?.RecordNotificationOrderCancel(Telemetry.Notifications.CancelResult.Cancelled);
            throw;
        }
        catch (Exception e) when (e is not NotificationCancelException)
        {
            throw CancelFailed(
                activity,
                cancellationToken.IsCancellationRequested,
                notificationOrderId,
                e,
                statusCode: null,
                reasonPhrase: null,
                content: null
            );
        }
    }

    private NotificationCancelException CancelFailed(
        Activity? activity,
        bool callerCancelled,
        Guid notificationOrderId,
        Exception innerException,
        HttpStatusCode? statusCode,
        string? reasonPhrase,
        string? content
    )
    {
        _telemetry?.RecordNotificationOrderCancel(Telemetry.Notifications.CancelResult.Error);

        var ex = new NotificationCancelException(
            $"Something went wrong when cancelling notification order {notificationOrderId}",
            statusCode,
            reasonPhrase,
            content,
            innerException
        );
        // A caller that cancels has not seen the operation fail.
        if (!(innerException is OperationCanceledException && callerCancelled))
            activity?.Errored(ex);
        return ex;
    }
}
