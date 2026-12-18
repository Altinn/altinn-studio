using System.Net;
using System.Text;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Notifications.Future;
using Microsoft.Extensions.Options;
using Moq;
using Moq.Protected;

namespace Altinn.App.Core.Tests.Features.Notifications.Future;

public class NotificationShipmentClientTests
{
    private static readonly Guid _shipmentId = Guid.Parse("0f7a2d4e-3b1c-4c8e-9a5d-6e2f1b3c4d5e");

    private static NotificationShipmentClient CreateClient(HttpResponseMessage response)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>()
            )
            .ReturnsAsync(response);

        var platformSettings = new Mock<IOptionsMonitor<PlatformSettings>>();
        platformSettings
            .Setup(x => x.CurrentValue)
            .Returns(new PlatformSettings { ApiNotificationEndpoint = "http://localhost:5101/notifications/api/v1/" });

        return new NotificationShipmentClient(new HttpClient(handler.Object), platformSettings.Object);
    }

    [Fact]
    public async Task GetShipment_ReadsTheStatusOfTheOrderAndEachRecipient()
    {
        const string body = """
            {
              "shipmentId": "0f7a2d4e-3b1c-4c8e-9a5d-6e2f1b3c4d5e",
              "sendersReference": "app-1337/abc",
              "type": "Notification",
              "status": "Order_Completed",
              "lastUpdate": "2026-12-09T12:10:00Z",
              "recipients": [
                { "type": "Email", "destination": "someone@example.no", "status": "Email_Delivered", "lastUpdate": "2026-12-09T12:09:00Z" },
                { "type": "SMS", "destination": "+4799999999", "status": "SMS_Failed_Expired", "lastUpdate": "2026-12-09T12:08:00Z" }
              ]
            }
            """;
        NotificationShipmentClient client = CreateClient(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            }
        );

        NotificationShipmentStatus status = await client.GetShipment(_shipmentId, CancellationToken.None);

        Assert.Equal(_shipmentId, status.ShipmentId);
        Assert.Equal("Order_Completed", status.Status);
        Assert.Collection(
            status.Recipients,
            email =>
            {
                Assert.Equal("Email", email.Type);
                Assert.Equal("Email_Delivered", email.Status);
            },
            sms =>
            {
                Assert.Equal("SMS", sms.Type);
                Assert.Equal("SMS_Failed_Expired", sms.Status);
            }
        );
    }

    [Theory]
    [InlineData("""{ "status": null, "recipients": [] }""")]
    [InlineData("""{ "status": "Order_Completed" }""")]
    [InlineData("""{ "status": "Order_Completed", "recipients": null }""")]
    [InlineData("""{ "status": "Order_Completed", "recipients": [null] }""")]
    [InlineData("""{ "status": "Order_Completed", "recipients": [{ "type": "Email", "status": null }] }""")]
    public async Task GetShipment_WithoutItsStatuses_FailsAsUnreadable(string body)
    {
        NotificationShipmentClient client = CreateClient(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            }
        );

        await Assert.ThrowsAsync<JsonException>(() => client.GetShipment(_shipmentId, CancellationToken.None));
    }

    [Fact]
    public async Task GetShipment_OnAnErrorResponse_LeavesTheBodyOutOfTheException()
    {
        const string body = """{ "detail": "Recipient someone@example.no (+4799999999) could not be read" }""";
        NotificationShipmentClient client = CreateClient(
            new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/problem+json"),
            }
        );

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetShipment(_shipmentId, CancellationToken.None)
        );

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Contains("500", exception.Message);
        Assert.Contains(_shipmentId.ToString(), exception.Message);
        Assert.DoesNotContain("someone@example.no", exception.Message);
        Assert.DoesNotContain("+4799999999", exception.Message);
    }
}
