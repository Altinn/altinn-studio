using System.Net;
using System.Text.Json.Nodes;
using LocalTest.Services.Nets;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LocalTest.Tests.Nets;

public class NetsWebhookSenderTests
{
    private const string ListenerUrl =
        "http://local.altinn.cloud:8000/ttd/payment-test/instances/501337/guid/payment/nets-webhook-listener";

    [Fact]
    public async Task SendAsync_PostsTheEventToTheRegisteredUrl_WithTheRegisteredAuthorization()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK);
        var payment = new NetsPaymentStore().Create(NetsPaymentsControllerTests.CreateRequest());

        await Sender(handler).SendAsync(payment, [NetsEvents.CheckoutCompleted, NetsEvents.ChargeCreated]);

        // Only the event the app registered.
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(ListenerUrl, request.Url);
        Assert.Equal("webhook-secret", request.Authorization);
        var body = JsonNode.Parse(request.Body)!;
        Assert.Equal(NetsEvents.CheckoutCompleted, body["event"]!.GetValue<string>());
        Assert.Equal(payment.Id, body["data"]!["paymentId"]!.GetValue<string>());
        Assert.Equal(NetsWebhookSender.MerchantId, body["merchantId"]!.GetValue<int>());
        Assert.True(DateTimeOffset.TryParse(body["timestamp"]!.GetValue<string>(), out _));
        Assert.Equal(32, body["id"]!.GetValue<string>().Length);

        var delivery = Assert.Single(payment.Deliveries);
        Assert.Equal(
            (NetsEvents.CheckoutCompleted, ListenerUrl, 200, null),
            (delivery.EventName, delivery.Url, delivery.StatusCode, delivery.Error)
        );
    }

    [Fact]
    public async Task SendAsync_ForAnEventNoHookIsFor_SendsNothing()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK);
        var payment = new NetsPaymentStore().Create(NetsPaymentsControllerTests.CreateRequest());

        await Sender(handler).SendAsync(payment, [NetsEvents.PaymentCreated]);

        Assert.Empty(handler.Requests);
        Assert.Empty(payment.Deliveries);
    }

    [Fact]
    public async Task SendAsync_RecordsWhatTheAppAnswered_AndAFailedDelivery()
    {
        var payment = new NetsPaymentStore().Create(NetsPaymentsControllerTests.CreateRequest());

        await Sender(new RecordingHandler(HttpStatusCode.InternalServerError))
            .SendAsync(payment, [NetsEvents.CheckoutCompleted]);
        await Sender(new RecordingHandler(null)).SendAsync(payment, [NetsEvents.CheckoutCompleted]);

        Assert.Equal(500, payment.Deliveries[0].StatusCode);
        Assert.Null(payment.Deliveries[1].StatusCode);
        Assert.Equal("connection refused", payment.Deliveries[1].Error);
    }

    private static NetsWebhookSender Sender(HttpMessageHandler handler) =>
        new(new HandlerFactory(handler), NullLogger<NetsWebhookSender>.Instance);

    private sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Answers every request with <c>status</c>, or fails it as an unreachable app when that is null.</summary>
    private sealed class RecordingHandler(HttpStatusCode? status) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Authorization, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests.Add(
                (
                    request.Method,
                    request.RequestUri!.ToString(),
                    request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : null,
                    await request.Content!.ReadAsStringAsync(cancellationToken)
                )
            );
            return status is { } code
                ? new HttpResponseMessage(code)
                : throw new HttpRequestException("connection refused");
        }
    }
}
