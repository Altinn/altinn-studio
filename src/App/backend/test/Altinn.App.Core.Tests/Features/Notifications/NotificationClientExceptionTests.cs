using System.Net;
using System.Text;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Notifications.Future;
using Altinn.App.Core.Features.Notifications.Order;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.App.Core.Models.Notifications.Order;
using Altinn.Common.AccessTokenClient.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Altinn.App.Core.Tests.Features.Notifications;

/// <summary>
/// Pins the exceptions the notification clients throw — message, inner exception — and that every
/// response they receive is disposed, whichever path the call takes.
/// </summary>
public class NotificationClientExceptionTests
{
    public const string Order = "order";
    public const string Cancel = "cancel";

    public static TheoryData<string, string> ErrorStatusCases =>
        new()
        {
            {
                Order,
                "Something went wrong when processing the notification order: StatusCode=400 Reason=Bad Request Body=problem"
            },
            {
                Cancel,
                $"Something went wrong when cancelling notification order {_orderId}: StatusCode=BadRequest\nReason=Bad Request\nBody=problem\n"
            },
        };

    public static TheoryData<string, string> InvalidJsonCases =>
        new()
        {
            {
                Order,
                "Something went wrong when processing the notification order: StatusCode=200 Reason=OK Body=not json"
            },
        };

    public static TheoryData<string, string> TransportFailureCases =>
        new()
        {
            { Order, "Something went wrong when processing the notification order: StatusCode= Reason= Body=" },
            {
                Cancel,
                $"Something went wrong when cancelling notification order {_orderId}: StatusCode=\nReason=\nBody=\n"
            },
        };

    public static TheoryData<string> AllClients => [Order, Cancel];

    private static readonly Guid _orderId = Guid.Parse("7d2a0c4e-58a4-4d8f-9f38-3f1a4f5f3c11");

    [Theory]
    [MemberData(nameof(ErrorStatusCases))]
    public async Task ErrorStatus_ThrowsWithStatusReasonAndBody(string client, string expectedMessage)
    {
        var response = new TrackingResponse(HttpStatusCode.BadRequest, "problem");

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Invoke(client, response));

        AssertNotificationException(client, exception);
        Assert.Equal(expectedMessage, exception.Message);
        Assert.IsType<HttpRequestException>(exception.InnerException);
        Assert.True(response.Disposed);
    }

    [Fact]
    public async Task ErrorStatus_LargeBody_IsTruncatedInOrderMessage()
    {
        string body = new('x', PlatformHttpResponse.MaxCapturedContentLength + 1);
        var response = new TrackingResponse(HttpStatusCode.BadGateway, body);

        var exception = await Assert.ThrowsAsync<NotificationOrderException>(() => Invoke(Order, response));

        Assert.EndsWith(
            $"Body={body[..PlatformHttpResponse.MaxCapturedContentLength]}… [truncated]",
            exception.Message
        );
    }

    [Theory]
    [MemberData(nameof(InvalidJsonCases))]
    public async Task InvalidJson_ThrowsWithStatusReasonAndBody(string client, string expectedMessage)
    {
        var response = new TrackingResponse(HttpStatusCode.OK, "not json");

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Invoke(client, response));

        AssertNotificationException(client, exception);
        Assert.Equal(expectedMessage, exception.Message);
        Assert.IsAssignableFrom<JsonException>(exception.InnerException);
        Assert.True(response.Disposed);
    }

    [Theory]
    [MemberData(nameof(TransportFailureCases))]
    public async Task TransportFailure_ThrowsWithoutResponseDetails(string client, string expectedMessage)
    {
        var transportFailure = new HttpRequestException("connection refused");

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Invoke(client, transportFailure));

        AssertNotificationException(client, exception);
        Assert.Equal(expectedMessage, exception.Message);
        Assert.Same(transportFailure, exception.InnerException);
    }

    [Theory]
    [MemberData(nameof(AllClients))]
    public async Task Success_DisposesResponse(string client)
    {
        string body = client switch
        {
            Order =>
                $"{{\"notificationOrderId\":\"{Guid.NewGuid()}\",\"notification\":{{\"shipmentId\":\"{Guid.NewGuid()}\"}}}}",
            _ => "{\"orderId\":\"order123\"}",
        };
        var response = new TrackingResponse(HttpStatusCode.OK, body);

        await Invoke(client, response);

        Assert.True(response.Disposed);
    }

    private static void AssertNotificationException(string client, Exception exception)
    {
        Type expected = client switch
        {
            Order => typeof(NotificationOrderException),
            Cancel => typeof(NotificationCancelException),
            _ => throw new ArgumentOutOfRangeException(nameof(client)),
        };
        Assert.IsType(expected, exception);
    }

    private static Task Invoke(string client, TrackingResponse response) =>
        Invoke(client, new StubHandler(() => response));

    private static Task Invoke(string client, Exception transportFailure) =>
        Invoke(client, new StubHandler(() => throw transportFailure));

    private static async Task Invoke(string client, HttpMessageHandler handler)
    {
        using var httpClient = new HttpClient(handler);
        var settings = Microsoft.Extensions.Options.Options.Create(new PlatformSettings());

        var appMetadata = new Mock<IAppMetadata>();
        appMetadata.Setup(a => a.ApplicationMetadata).Returns(new ApplicationMetadata("ttd/test-app"));

        var accessTokenGenerator = new Mock<IAccessTokenGenerator>();
        accessTokenGenerator.Setup(a => a.GenerateAccessToken(It.IsAny<string>(), It.IsAny<string>())).Returns("token");

        switch (client)
        {
            case Order:
                await new NotificationOrderClient(
                    NullLogger<NotificationOrderClient>.Instance,
                    httpClient,
                    settings,
                    appMetadata.Object,
                    accessTokenGenerator.Object
                ).Order(
                    new NotificationOrderRequest
                    {
                        IdempotencyId = "idempotency",
                        SendersReference = "testref",
                        Recipient = new(),
                    },
                    default
                );
                break;
            case Cancel:
                await new NotificationCancelClient(
                    NullLogger<NotificationCancelClient>.Instance,
                    httpClient,
                    settings,
                    appMetadata.Object,
                    accessTokenGenerator.Object
                ).Cancel(_orderId, default);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(client));
        }
    }

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(respond());
    }

    private sealed class TrackingResponse : HttpResponseMessage
    {
        public bool Disposed { get; private set; }

        public TrackingResponse(HttpStatusCode statusCode, string body)
            : base(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
