using System.Text;
using System.Text.Json.Nodes;

namespace LocalTest.Services.Nets;

/// <summary>Sends the webhooks an app registered with a payment.</summary>
public interface INetsWebhookSender
{
    /// <summary>
    /// Sends each of <paramref name="events"/> to the payment's webhooks for it, in the background, as Nets calls the
    /// app after it has answered the payer.
    /// </summary>
    void Send(NetsPayment payment, params string[] events);
}

/// <summary>
/// Delivers webhooks as Nets does: a <c>POST</c> of <c>{id, merchantId, timestamp, event, data}</c> to the URL the
/// app registered under <c>notifications.webHooks</c>, with the value it registered as the <c>Authorization</c>
/// header. App-lib registers <c>payment.checkout.completed</c> on its own instance's address, which in Localtest is
/// Localtest itself, so the delivery reaches the app the way the browser does. Each attempt is recorded on the
/// payment, and the header is never logged or shown.
/// </summary>
public sealed class NetsWebhookSender(IHttpClientFactory httpClientFactory, ILogger<NetsWebhookSender> logger)
    : INetsWebhookSender
{
    /// <summary>The name of the HTTP client deliveries use.</summary>
    public const string HttpClientName = "NetsWebhooks";

    /// <summary>The merchant id in every webhook. App-lib does not read it.</summary>
    internal const int MerchantId = 100017120;

    public void Send(NetsPayment payment, params string[] events)
    {
        _ = SendAsync(payment, events);
    }

    /// <summary>Delivers the webhooks one after another, and completes when all are delivered or have failed.</summary>
    internal async Task SendAsync(NetsPayment payment, IReadOnlyCollection<string> events)
    {
        if (payment.Request["notifications"]?["webHooks"] is not JsonArray hooks)
        {
            return;
        }

        foreach (var hook in hooks.OfType<JsonObject>())
        {
            var eventName = NetsPayment.Text(hook["eventName"]);
            var url = NetsPayment.Text(hook["url"]);
            if (eventName is not null && url is not null && events.Contains(eventName))
            {
                await Deliver(payment, eventName, url, NetsPayment.Text(hook["authorization"]));
            }
        }
    }

    private async Task Deliver(NetsPayment payment, string eventName, string url, string? authorization)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(Body(payment, eventName).ToJsonString(), Encoding.UTF8, "application/json"),
            };
            if (!string.IsNullOrEmpty(authorization))
            {
                request.Headers.TryAddWithoutValidation("Authorization", authorization);
            }

            using var response = await httpClientFactory.CreateClient(HttpClientName).SendAsync(request);
            var status = (int)response.StatusCode;
            payment.AddDelivery(new NetsWebhookDelivery(DateTimeOffset.UtcNow, eventName, url, status, null));
            logger.LogInformation(
                "Nets webhook {Event} for payment {PaymentId} to {Url}: {StatusCode}",
                eventName,
                payment.Id,
                url,
                status
            );
        }
        catch (Exception e)
            when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            payment.AddDelivery(new NetsWebhookDelivery(DateTimeOffset.UtcNow, eventName, url, null, e.Message));
            logger.LogWarning(
                "Nets webhook {Event} for payment {PaymentId} to {Url} failed: {Error}",
                eventName,
                payment.Id,
                url,
                e.Message
            );
        }
    }

    /// <summary>The webhook's body as Nets sends it, with the order app-lib's handler can read.</summary>
    internal static JsonObject Body(NetsPayment payment, string eventName) =>
        new()
        {
            ["id"] = NetsPaymentStore.NewId(),
            ["merchantId"] = MerchantId,
            ["timestamp"] = NetsPayment.Timestamp(DateTimeOffset.UtcNow),
            ["event"] = eventName,
            ["data"] = new JsonObject
            {
                ["paymentId"] = payment.Id,
                ["order"] = new JsonObject
                {
                    ["amount"] = new JsonObject { ["amount"] = payment.Amount, ["currency"] = payment.Currency },
                    ["reference"] = payment.Reference,
                    ["orderItems"] = payment.Items.DeepClone(),
                },
            },
        };
}

/// <summary>The webhook events the fake raises, by Nets' names.</summary>
public static class NetsEvents
{
    public const string PaymentCreated = "payment.created";
    public const string CheckoutCompleted = "payment.checkout.completed";
    public const string ChargeCreated = "payment.charge.created.v2";
}
