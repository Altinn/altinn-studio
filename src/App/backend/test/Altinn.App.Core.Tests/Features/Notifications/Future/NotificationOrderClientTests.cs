using System.Net;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Notifications.Future;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.Common.AccessTokenClient.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Altinn.App.Core.Tests.Features.Notifications.Future;

/// <summary>
/// Checks the body the client posts against what Altinn Notifications reads.
/// </summary>
public class NotificationOrderClientTests
{
    // A fixed time in the past: a client that read the system clock instead would see every send time here as due.
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2020, 6, 1, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(SendingTimePolicy.Daytime, 2)]
    [InlineData(SendingTimePolicy.Anytime, 1)]
    public async Task SendingTimePolicy_IsSentAsNotificationsValue(SendingTimePolicy policy, int expected)
    {
        JsonElement body = await PostedBody(Request(sms: Sms() with { SendingTimePolicy = policy }));

        Assert.Equal(expected, SendingTimePolicyOf(body));
    }

    [Fact]
    public async Task SendingTimePolicy_Unset_IsSentAsDaytime()
    {
        JsonElement body = await PostedBody(Request(sms: Sms()));

        Assert.Equal(2, SendingTimePolicyOf(body));
    }

    [Fact]
    public async Task RequestedSendTime_Unset_IsLeftOut()
    {
        JsonElement body = await PostedBody(Request());

        Assert.False(body.TryGetProperty("requestedSendTime", out _));
    }

    [Theory]
    [InlineData(DateTimeKind.Utc, 0)]
    [InlineData(DateTimeKind.Local, 0)]
    [InlineData(DateTimeKind.Utc, -60)]
    public async Task RequestedSendTime_NowOrEarlier_IsLeftOut(DateTimeKind kind, int minutesFromNow)
    {
        DateTime sendTime = Now(kind).AddMinutes(minutesFromNow);

        JsonElement body = await PostedBody(Request() with { RequestedSendTime = sendTime });

        Assert.False(body.TryGetProperty("requestedSendTime", out _));
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    public async Task RequestedSendTime_OneMinuteFromTheCallersNow_IsLeftOut(DateTimeKind kind)
    {
        // What the v8 to v9 upgrade writes: the caller's now plus a minute, taken just before the client reads
        // its clock.
        DateTime sendTime = Now(kind).AddMinutes(1);
        _time.Advance(TimeSpan.FromSeconds(1));

        JsonElement body = await PostedBody(Request() with { RequestedSendTime = sendTime });

        Assert.False(body.TryGetProperty("requestedSendTime", out _));
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    public async Task RequestedSendTime_Later_IsSentWithItsTimeZone(DateTimeKind kind)
    {
        DateTime sendTime = Now(kind).AddHours(1);

        JsonElement body = await PostedBody(Request() with { RequestedSendTime = sendTime });

        DateTimeOffset sent = body.GetProperty("requestedSendTime").GetDateTimeOffset();
        Assert.Equal(sendTime.ToUniversalTime(), sent.UtcDateTime);
        Assert.Matches("(Z|[+-][0-9]{2}:[0-9]{2})$", body.GetProperty("requestedSendTime").GetString());
    }

    [Theory]
    [InlineData(2020)]
    [InlineData(2030)]
    public async Task RequestedSendTime_WithoutTimeZone_IsSentAsSet(int year)
    {
        var sendTime = new DateTime(year, 1, 1, 12, 0, 0, DateTimeKind.Unspecified);

        JsonElement body = await PostedBody(Request() with { RequestedSendTime = sendTime });

        Assert.Equal($"{year}-01-01T12:00:00", body.GetProperty("requestedSendTime").GetString());
    }

    private DateTime Now(DateTimeKind kind)
    {
        DateTime utcNow = _time.GetUtcNow().UtcDateTime;
        return kind == DateTimeKind.Local ? utcNow.ToLocalTime() : utcNow;
    }

    private static int SendingTimePolicyOf(JsonElement body) =>
        body.GetProperty("recipient")
            .GetProperty("recipientSms")
            .GetProperty("smsSettings")
            .GetProperty("sendingTimePolicy")
            .GetInt32();

    private static SmsSendingOptions Sms() => new() { Sender = "Altinn", Body = "Body" };

    private static NotificationOrderRequest Request(SmsSendingOptions? sms = null) =>
        new()
        {
            IdempotencyId = "idempotency",
            SendersReference = "reference",
            Recipient = new NotificationRecipient
            {
                RecipientSms = new RecipientSms { PhoneNumber = "+4799999999", Settings = sms ?? Sms() },
            },
        };

    private async Task<JsonElement> PostedBody(NotificationOrderRequest request)
    {
        var handler = new CapturingHandler();
        using var httpClient = new HttpClient(handler);

        var appMetadata = new Mock<IAppMetadata>();
        appMetadata.Setup(a => a.ApplicationMetadata).Returns(new ApplicationMetadata("ttd/test-app"));
        var accessTokenGenerator = new Mock<IAccessTokenGenerator>();
        accessTokenGenerator.Setup(a => a.GenerateAccessToken(It.IsAny<string>(), It.IsAny<string>())).Returns("token");

        var client = new NotificationOrderClient(
            NullLogger<NotificationOrderClient>.Instance,
            httpClient,
            Microsoft.Extensions.Options.Options.Create(TestRuntimeConfiguration.PlatformSettings()),
            appMetadata.Object,
            accessTokenGenerator.Object,
            timeProvider: _time
        );

        await client.Order(request, default);

        using JsonDocument document = JsonDocument.Parse(
            handler.Body ?? throw new InvalidOperationException("No request")
        );
        return document.RootElement.Clone();
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent(
                    $"{{\"notificationOrderId\":\"{Guid.NewGuid()}\",\"notification\":{{\"shipmentId\":\"{Guid.NewGuid()}\"}}}}"
                ),
            };
        }
    }
}
