using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.EnvTopology;
using LocalTest.Configuration;
using LocalTest.Controllers;
using LocalTest.Models;
using LocalTest.Notifications.LocalTestNotifications;
using LocalTest.Services.Correspondence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace LocalTest.Tests.Notifications;

public sealed class LocalFutureOrdersControllerTests : IDisposable
{
    private const string ExternalIdentity = "urn:altinn:person:idporten-email:ola@example.com";

    /// <summary>The send condition as the app gives it in a local run: its own address, with a token.</summary>
    private const string ConditionEndpoint =
        "http://local.altinn.cloud:8000/ttd/app/api/v1/notification-webhook-listener/1337/abc?code=token";

    /// <summary>Where Localtest sends the send condition: to itself, for its route to the app.</summary>
    private static readonly (Uri, string) _askedAtLocaltest = (
        new Uri("http://localhost:5101/ttd/app/api/v1/notification-webhook-listener/1337/abc?code=token"),
        "local.altinn.cloud:8000"
    );

    private readonly string _storagePath = Path.Join(Path.GetTempPath(), $"localtest-future-orders-{Guid.NewGuid():N}");
    private readonly AppStub _app = new();
    private readonly Clock _clock = new();
    private readonly LocalFutureOrdersController _controller;
    private readonly LocalShipmentProcessor _processor;

    public LocalFutureOrdersControllerTests()
    {
        _controller = Controller(_storagePath + Path.DirectorySeparatorChar);
        _processor = Processor(Topology("ttd/app"));
    }

    private LocalShipmentProcessor Processor(BoundTopologyIndexAccessor topology) =>
        new(
            Settings(_storagePath + Path.DirectorySeparatorChar),
            new LocalSendConditionClient(
                _app,
                topology,
                Options.Create(new GeneralSettings { PlatformEndpoint = "http://localhost:5101/" }),
                NullLogger<LocalSendConditionClient>.Instance
            ),
            _clock,
            NullLogger<LocalShipmentProcessor>.Instance
        );

    private LocalFutureOrdersController Controller(string storageBasePath) => new(Settings(storageBasePath), _clock);

    private static IOptions<LocalPlatformSettings> Settings(string storageBasePath) =>
        Options.Create(new LocalPlatformSettings { LocalTestingStorageBasePath = storageBasePath });

    /// <summary>The time Localtest sees. It stands still unless a test moves it.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Localtest's route to an app, as studioctl registers it for a running app.</summary>
    private static BoundTopologyIndexAccessor Topology(string appId, bool enabled = true)
    {
        var config = new BoundTopologyConfig
        {
            Version = 1,
            Routes =
            [
                new BoundTopologyRoute
                {
                    Component = "app",
                    Enabled = enabled,
                    Destination = new BoundTopologyDestination
                    {
                        Kind = "http",
                        Location = "host",
                        Url = "http://host.test:5005",
                    },
                    Match = new BoundTopologyRouteMatch { Host = "local.altinn.cloud", PathPrefix = $"/{appId}" },
                    Metadata = [new BoundTopologyMetadataEntry { Key = BoundTopologyMetadataKeys.AppId, Value = appId }],
                },
            ],
        };
        var monitor = new Mock<IOptionsMonitor<BoundTopologyConfig>>();
        monitor.Setup(m => m.Get(It.IsAny<string?>())).Returns(config);
        return new BoundTopologyIndexAccessor(monitor.Object, new BoundTopologyOptions());
    }

    /// <summary>
    /// The app's send condition. It says send unless told otherwise, and records where and for which host it is asked.
    /// </summary>
    private sealed class AppStub : HttpMessageHandler, IHttpClientFactory
    {
        public ConcurrentQueue<Func<HttpResponseMessage>> Answers { get; } = [];

        public ConcurrentQueue<(Uri Address, string? Host)> Asked { get; } = [];

        /// <summary>When set, the first <see cref="Held"/> requests wait for it before they are answered.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public int Held { get; set; } = 1;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            bool held;
            lock (Asked)
            {
                held = Asked.Count < Held;
                Asked.Enqueue((request.RequestUri!, request.Headers.Host));
            }
            if (held && Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }
            return Answers.TryDequeue(out var answer) ? answer() : SendNotification(true);
        }
    }

    private static async Task Until(Func<Task<bool>> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "Waited 30 seconds in vain.");
            await Task.Delay(50);
        }
    }

    private async Task<string?> Status(Guid shipmentId) => (await Shipment(shipmentId)).GetProperty("status").GetString();

    private static HttpResponseMessage SendNotification(bool send) =>
        Respond(HttpStatusCode.OK, $$"""{ "sendNotification": {{(send ? "true" : "false")}} }""");

    private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public void Dispose()
    {
        if (Directory.Exists(_storagePath))
        {
            Directory.Delete(_storagePath, recursive: true);
        }
    }

    private static JsonObject Order(
        string idempotencyId,
        DateTimeOffset sendTime,
        string channel,
        string subject = "Hello",
        string conditionEndpoint = $"\"{ConditionEndpoint}\""
    ) =>
        JsonNode
            .Parse(
                $$"""
                {
                  "idempotencyId": "{{idempotencyId}}",
                  "sendersReference": "app-1337/abc",
                  "requestedSendTime": "{{sendTime:O}}",
                  "conditionEndpoint": {{conditionEndpoint}},
                  "recipient": {
                    "recipientPerson": {
                      "nationalIdentityNumber": "01899699552",
                      "channelSchema": {{(int.TryParse(channel, out _) ? channel : $"\"{channel}\"")}},
                      "emailSettings": { "subject": "{{subject}}", "body": "Body" },
                      "smsSettings": { "body": "Body" }
                    }
                  }
                }
                """
            )!
            .AsObject();

    /// <summary>
    /// A reminder as NotificationService builds it, with the given properties for when it goes out. From
    /// <c>SendAfterDays</c> that is a delay and no send time of its own.
    /// </summary>
    private static JsonNode Reminder(string schedule) =>
        JsonNode.Parse(
            $$"""
            {
              "conditionEndpoint": "{{ConditionEndpoint}}",
              {{schedule}}
              "recipient": {
                "recipientPerson": {
                  "nationalIdentityNumber": "01899699552",
                  "resourceId": "urn:altinn:resource:app_ttd_app",
                  "channelSchema": 4,
                  "ignoreReservation": false,
                  "emailSettings": { "subject": "Reminder", "body": "Body", "contentType": 0 },
                  "smsSettings": { "sender": "Altinn", "body": "Body", "sendingTimePolicy": 1 }
                }
              }
            }
            """
        )!;

    private const string SevenDaysLater = "\"delayDays\": 7,";

    private static string ExternalIdentityRecipient(int channelSchema, string text) =>
        $$"""
        {
          "recipientExternalIdentity": {
            "externalIdentity": "{{ExternalIdentity}}",
            "resourceId": "urn:altinn:resource:app_ttd_app",
            "channelSchema": {{channelSchema}},
            "emailSettings": { "subject": "{{text}} subject", "body": "{{text}} email", "contentType": 0 },
            "smsSettings": { "sender": "Altinn", "body": "{{text}} sms", "sendingTimePolicy": 1 }
          }
        }
        """;

    /// <summary>
    /// An order as NotificationService places it for an instance owner with an external identity, with a reminder
    /// that has texts of its own.
    /// </summary>
    private static JsonObject ExternalIdentityOrder(DateTimeOffset sendTime, int channelSchema) =>
        JsonNode
            .Parse(
                $$"""
                {
                  "idempotencyId": "{{Guid.NewGuid()}}",
                  "sendersReference": "app-1337/abc",
                  "requestedSendTime": "{{sendTime:O}}",
                  "conditionEndpoint": "{{ConditionEndpoint}}",
                  "recipient": {{ExternalIdentityRecipient(channelSchema, "Notification")}},
                  "reminders": [
                    {
                      "conditionEndpoint": "{{ConditionEndpoint}}",
                      "delayDays": 7,
                      "recipient": {{ExternalIdentityRecipient(channelSchema, "Reminder")}}
                    }
                  ]
                }
                """
            )!
            .AsObject();

    private static JsonElement Body(IActionResult result) =>
        JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<ObjectResult>(result).Value);

    private async Task<JsonElement> Shipment(Guid shipmentId) =>
        Body(await _controller.GetShipment(shipmentId));

    private static Guid ShipmentId(JsonElement order) =>
        order.GetProperty("Notification").GetProperty("ShipmentId").GetGuid();

    private static Guid ReminderShipmentId(JsonElement order) =>
        order.GetProperty("Reminders")[0].GetProperty("ShipmentId").GetGuid();

    private async Task ClearMessagesPage()
    {
        var settings = Settings(_storagePath + Path.DirectorySeparatorChar);
        using var repository = new LocalCorrespondenceRepository(settings, NullLogger<LocalCorrespondenceRepository>.Instance);
        await new MessagesController(repository, settings).Clear();
    }

    private async Task<List<NotificationOrderView>> MessagesPageOrdersBySendTime(string? storageBasePath = null)
    {
        var settings = Options.Create(
            new LocalPlatformSettings
            {
                LocalTestingStorageBasePath = storageBasePath ?? _storagePath + Path.DirectorySeparatorChar,
            }
        );
        using var repository = new LocalCorrespondenceRepository(
            settings,
            NullLogger<LocalCorrespondenceRepository>.Instance
        );
        var page = Assert.IsType<MessagesViewModel>(
            Assert.IsType<ViewResult>(await new MessagesController(repository, settings).Index()).Model
        );
        return [.. page.NotificationOrders.OrderBy(o => o.RequestedSendTime)];
    }

    [Fact]
    public async Task Post_RepeatedIdempotencyId_ReturnsTheFirstOrder()
    {
        var first = await _controller.Post(Order("order-1", DateTimeOffset.UtcNow, "Email"));
        var second = await _controller.Post(Order("order-1", DateTimeOffset.UtcNow.AddDays(1), "Sms"));

        Assert.IsType<CreatedResult>(first);
        Assert.IsType<OkObjectResult>(second);
        Assert.Equal(ShipmentId(Body(first)), ShipmentId(Body(second)));
    }

    [Fact]
    public async Task GetShipment_BeforeTheSendTime_HasNoRecipientsYet()
    {
        var order = Body(await _controller.Post(Order("order-2", DateTimeOffset.UtcNow.AddHours(1), "Email")));

        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal("Order_Registered", shipment.GetProperty("status").GetString());
        Assert.Equal(0, shipment.GetProperty("recipients").GetArrayLength());
        Assert.Empty(_app.Asked);
    }

    [Theory]
    [InlineData("EmailAndSms", "Hello", "Order_Completed", "Email_Delivered", "SMS_Delivered")]
    [InlineData("EmailAndSms", "localtest:failed", "Order_Completed", "Email_Failed_Bounced", "SMS_Failed_InvalidRecipient")]
    [InlineData("Email", "localtest:reserved", "Order_Completed", "Email_Failed_RecipientReserved")]
    [InlineData("Sms", "localtest:pending", "Order_Processing", "SMS_New")]
    // The app libraries send the channel schema as its position in the enum: 4 is EmailAndSms.
    [InlineData("4", "Hello", "Order_Completed", "Email_Delivered", "SMS_Delivered")]
    public async Task GetShipment_AfterTheSendTime_ReportsEachChannel(
        string channel,
        string subject,
        string expectedStatus,
        params string[] expectedChannelStatuses
    )
    {
        var order = Body(
            await _controller.Post(Order(Guid.NewGuid().ToString(), _clock.Now, channel, subject))
        );

        await _processor.ProcessDueShipments();

        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal(expectedStatus, shipment.GetProperty("status").GetString());
        Assert.Equal(
            expectedChannelStatuses,
            shipment.GetProperty("recipients").EnumerateArray().Select(r => r.GetProperty("status").GetString())
        );
    }

    [Fact]
    public async Task Post_ListsTheNotificationAndItsRemindersOnTheMessagesPage()
    {
        var order = Order("order-3", DateTimeOffset.UtcNow.AddMinutes(5), "EmailAndSms");
        order["reminders"] = new JsonArray(
            JsonNode.Parse(
                $$"""
                {
                  "requestedSendTime": "{{DateTimeOffset.UtcNow.AddDays(7):O}}",
                  "recipient": {
                    "recipientPerson": {
                      "nationalIdentityNumber": "01899699552",
                      "channelSchema": "Email",
                      "emailSettings": { "subject": "Reminder", "body": "Body" }
                    }
                  }
                }
                """
            )
        );
        await _controller.Post(order);

        var listed = await MessagesPageOrdersBySendTime();
        Assert.Equal(["EmailAndSms", "Email"], listed.Select(o => o.Channel));
        Assert.Equal(["person 01899699552"], listed[0].Recipients);
        Assert.Equal(["Email", "SMS"], listed[0].Templates.Select(t => t.Kind));
        Assert.Equal("Hello", listed[0].Templates[0].Subject);
        Assert.Equal("Reminder", Assert.Single(listed[1].Templates).Subject);
    }

    [Fact]
    public async Task GetShipment_ReminderWithDelayDays_IsNotDeliveredWithTheNotification()
    {
        var request = Order("order-4", _clock.Now, "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        var order = Body(await _controller.Post(request));

        await _processor.ProcessDueShipments();

        var notification = await Shipment(ShipmentId(order));
        var reminder = await Shipment(ReminderShipmentId(order));

        Assert.Equal("Order_Completed", notification.GetProperty("status").GetString());
        Assert.Equal("Order_Registered", reminder.GetProperty("status").GetString());
        Assert.Equal(0, reminder.GetProperty("recipients").GetArrayLength());
    }

    [Theory]
    // The order goes out in two days, so its reminder nine days after it was placed, not seven.
    [InlineData(10, "Order_Completed", 2)]
    [InlineData(8, "Order_Registered", 0)]
    public async Task GetShipment_ReminderWithDelayDays_CountsFromTheOrdersSendTime(
        int daysAfterPlacing,
        string expectedStatus,
        int expectedRecipients
    )
    {
        var request = Order("order-5", _clock.Now.AddDays(2), "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        var order = Body(await _controller.Post(request));

        _clock.Now = _clock.Now.AddDays(daysAfterPlacing);
        await _processor.ProcessDueShipments();

        var reminder = await Shipment(ReminderShipmentId(order));

        Assert.Equal(expectedStatus, reminder.GetProperty("status").GetString());
        Assert.Equal(expectedRecipients, reminder.GetProperty("recipients").GetArrayLength());
    }

    [Fact]
    public async Task Post_ReminderWithDelayDays_ListsItsCalculatedSendTime()
    {
        var sendTime = DateTimeOffset.UtcNow.AddDays(3);
        var request = Order("order-6", sendTime, "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        await _controller.Post(request);

        var listed = await MessagesPageOrdersBySendTime();

        Assert.Equal([sendTime, sendTime.AddDays(7)], listed.Select(o => o.RequestedSendTime));
    }

    [Theory]
    // An explicit send time stands on its own, on either side of the order's. These are read 45 minutes later.
    [InlineData(60, 30, "Order_Completed")]
    [InlineData(30, 60, "Order_Registered")]
    public async Task GetShipment_ReminderWithRequestedSendTime_KeepsThatTime(
        int orderSendTimeInMinutes,
        int reminderSendTimeInMinutes,
        string expectedStatus
    )
    {
        var request = Order("order-7", _clock.Now.AddMinutes(orderSendTimeInMinutes), "4");
        var reminderSendTime = _clock.Now.AddMinutes(reminderSendTimeInMinutes);
        request["reminders"] = new JsonArray(Reminder($"\"requestedSendTime\": \"{reminderSendTime:O}\","));

        var order = Body(await _controller.Post(request));

        _clock.Now = _clock.Now.AddMinutes(45);
        await _processor.ProcessDueShipments();

        var shipment = await Shipment(ReminderShipmentId(order));
        Assert.Equal(expectedStatus, shipment.GetProperty("status").GetString());
    }

    [Theory]
    // Notifications' validator refuses these, so an app must not get further here than it would in the cloud.
    [InlineData("")]
    [InlineData("\"delayDays\": 0,")]
    [InlineData("\"delayDays\": 7, \"requestedSendTime\": \"2100-01-01T00:00:00Z\",")]
    [InlineData("\"delayDays\": \"seven\",")]
    [InlineData("\"requestedSendTime\": \"next week\",")]
    [InlineData("\"requestedSendTime\": \"2100-01-01T00:00:00\",")]
    [InlineData("\"requestedSendTime\": \"2020-01-01T00:00:00Z\",")]
    [InlineData("\"delayDays\": 2147483647,")]
    public async Task Post_ReminderWithoutOneValidSchedule_IsRefusedAndStoresNothing(string schedule)
    {
        var request = Order("order-8", DateTimeOffset.UtcNow, "4");
        request["reminders"] = new JsonArray(Reminder(schedule));

        Assert.IsType<BadRequestObjectResult>(await _controller.Post(request));

        Assert.Empty(await MessagesPageOrdersBySendTime());
        var retried = Order("order-8", DateTimeOffset.UtcNow, "4");
        retried["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        Assert.IsType<CreatedResult>(await _controller.Post(retried));
    }

    [Theory]
    // NotificationService always asks for EmailPreferred (2) for an external identity. Notifications takes any schema.
    [InlineData(2, "EmailPreferred", "Email")]
    [InlineData(1, "Sms", "SMS")]
    [InlineData(4, "EmailAndSms", "Email", "SMS")]
    public async Task Post_ExternalIdentity_ListsTheIdentityWithItsChannelAndTexts(
        int channelSchema,
        string expectedChannel,
        params string[] expectedKinds
    )
    {
        await _controller.Post(ExternalIdentityOrder(DateTimeOffset.UtcNow.AddMinutes(5), channelSchema));

        var listed = await MessagesPageOrdersBySendTime();

        Assert.Equal(2, listed.Count);
        foreach (var (listedOrder, text) in listed.Zip(["Notification", "Reminder"]))
        {
            Assert.Equal(expectedChannel, listedOrder.Channel);
            Assert.Equal([$"external identity {ExternalIdentity}"], listedOrder.Recipients);
            Assert.Equal("urn:altinn:resource:app_ttd_app", listedOrder.ResourceId);
            Assert.Equal(expectedKinds, listedOrder.Templates.Select(t => t.Kind));
            foreach (var template in listedOrder.Templates)
            {
                Assert.Equal(template.Kind == "Email" ? $"{text} subject" : null, template.Subject);
                Assert.Equal($"{text} {template.Kind.ToLowerInvariant()}", template.Body);
            }
        }
    }

    [Theory]
    [InlineData(2, "Email_Delivered")]
    [InlineData(1, "SMS_Delivered")]
    [InlineData(4, "Email_Delivered", "SMS_Delivered")]
    public async Task GetShipment_ExternalIdentity_ReportsEachChannelItAskedFor(
        int channelSchema,
        params string[] expectedChannelStatuses
    )
    {
        var order = Body(
            await _controller.Post(ExternalIdentityOrder(_clock.Now, channelSchema))
        );

        await _processor.ProcessDueShipments();

        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal(
            expectedChannelStatuses,
            shipment.GetProperty("recipients").EnumerateArray().Select(r => r.GetProperty("status").GetString())
        );
    }

    [Fact]
    public async Task Post_WithoutRequestedSendTime_GoesOutNow()
    {
        // The app leaves the send time out of an order that is due.
        DateTimeOffset placed = _clock.Now;
        var request = Order("order-33", placed, "4");
        request.Remove("requestedSendTime");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        var order = Body(await _controller.Post(request));

        await _processor.ProcessDueShipments();

        Assert.Equal("Order_Completed", (await Shipment(ShipmentId(order))).GetProperty("status").GetString());
        Assert.Equal("Order_Registered", (await Shipment(ReminderShipmentId(order))).GetProperty("status").GetString());
        Assert.Equal(
            [placed, placed.AddDays(7)],
            (await MessagesPageOrdersBySendTime()).Select(o => o.RequestedSendTime)
        );
    }

    [Theory]
    [InlineData("next week")]
    [InlineData("2100-01-01T00:00:00")]
    [InlineData("2020-01-01T00:00:00Z")]
    public async Task Post_RequestedSendTimeNotificationsRefuses_IsRefused(string sendTime)
    {
        var request = Order("order-9", _clock.Now, "4");
        request["requestedSendTime"] = JsonNode.Parse($"\"{sendTime}\"");

        Assert.IsType<BadRequestObjectResult>(await _controller.Post(request));
    }

    [Theory]
    // Notifications compares the send time with its clock when the order arrives.
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public async Task Post_RequestedSendTime_IsTakenFromNowOn(int millisecondsFromNow, bool taken)
    {
        var request = Order("order-35", _clock.Now.AddMilliseconds(millisecondsFromNow), "4");

        IActionResult result = await _controller.Post(request);

        Assert.Equal(taken, result is CreatedResult);
    }

    [Theory]
    [InlineData("""{ "recipientEmail": { "emailAddress": "ola@example.no", "emailSettings": { "subject": "S", "body": "B" } } }""", "Email", "ola@example.no")]
    [InlineData("""{ "recipientSms": { "phoneNumber": "+4791234567", "smsSettings": { "body": "B" } } }""", "SMS", "+4791234567")]
    public async Task GetShipment_RecipientGivenByAddress_ReportsThatAddress(string recipient, string channel, string address)
    {
        var request = Order("order-34", _clock.Now, "4", conditionEndpoint: "null");
        request["recipient"] = JsonNode.Parse(recipient);
        var order = Body(await _controller.Post(request));

        var sent = Assert.Single((await Shipment(ShipmentId(order))).GetProperty("recipients").EnumerateArray());

        Assert.Equal(channel, sent.GetProperty("type").GetString());
        Assert.Equal(address, sent.GetProperty("destination").GetString());
    }

    [Fact]
    public async Task Post_ShipmentNotStored_LetsARetryRegisterTheOrder()
    {
        // A file where the shipments folder belongs fails the shipment write.
        string shipmentsFolder = Path.Join(_storagePath, "notifications", "shipments");
        Directory.CreateDirectory(Path.GetDirectoryName(shipmentsFolder)!);
        await File.WriteAllTextAsync(shipmentsFolder, "");
        await Assert.ThrowsAnyAsync<IOException>(() => _controller.Post(Order("order-10", DateTimeOffset.UtcNow, "4")));
        File.Delete(shipmentsFolder);

        var retried = await _controller.Post(Order("order-10", DateTimeOffset.UtcNow, "4"));

        Assert.IsType<CreatedResult>(retried);
        Assert.IsType<OkObjectResult>(await _controller.GetShipment(ShipmentId(Body(retried))));
    }

    [Fact]
    public async Task Post_StorageBasePathWithoutSeparator_ListsTheOrderOnTheMessagesPage()
    {
        var controller = Controller(_storagePath);

        await controller.Post(Order("order-11", DateTimeOffset.UtcNow, "4"));

        Assert.Single(await MessagesPageOrdersBySendTime(_storagePath));
    }

    [Fact]
    public async Task ProcessDueShipments_AsksTheAppOnceThroughLocaltestsRouteToIt()
    {
        var order = Body(await _controller.Post(Order("order-12", _clock.Now, "4")));

        await _processor.ProcessDueShipments();
        await _processor.ProcessDueShipments();
        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal("Order_Completed", shipment.GetProperty("status").GetString());
        Assert.Equal([_askedAtLocaltest], _app.Asked);
    }

    [Fact]
    public async Task ProcessDueShipments_SendConditionAtAnotherPort_StillGoesToLocaltest()
    {
        // The URL picks the app and the path; it cannot point Localtest at another port.
        await _controller.Post(
            Order(
                "order-26",
                _clock.Now,
                "4",
                conditionEndpoint: $"\"{ConditionEndpoint.Replace(":8000", ":22", StringComparison.Ordinal)}\""
            )
        );

        await _processor.ProcessDueShipments();

        var (address, host) = Assert.Single(_app.Asked);
        Assert.Equal(_askedAtLocaltest.Item1, address);
        Assert.Equal("local.altinn.cloud:22", host);
    }

    [Fact]
    public async Task ProcessDueShipments_AppRouteDisabled_IsNotAsked()
    {
        var order = Body(await _controller.Post(Order("order-27", _clock.Now, "4")));

        await Processor(Topology("ttd/app", enabled: false)).ProcessDueShipments();

        Assert.Equal("Order_Retrying", await Status(ShipmentId(order)));
        Assert.Empty(_app.Asked);
    }

    [Fact]
    public async Task OrderNotStoredInFull_IsNeitherShownNorAskedAbout()
    {
        var order = Body(await _controller.Post(Order("order-28", _clock.Now, "4")));
        // As if Localtest stopped before it stored the order itself, after its shipments.
        foreach (string orderFile in Directory.GetFiles(Path.Join(_storagePath, "notifications", "future-orders")))
        {
            File.Delete(orderFile);
        }

        await _processor.ProcessDueShipments();

        Assert.Empty(_app.Asked);
        Assert.IsType<NotFoundResult>(await _controller.GetShipment(ShipmentId(order)));
        Assert.Empty(await MessagesPageOrdersBySendTime());
    }

    [Fact]
    public async Task ProcessDueShipments_OrderClearedWhileWaitingForItsTurn_IsNotAskedAbout()
    {
        _app.Hold = new TaskCompletionSource();
        _app.Held = 8;
        for (int i = 0; i < 9; i++)
        {
            await _controller.Post(Order($"order-33-{i}", _clock.Now, "4"));
        }

        Task processing = _processor.ProcessDueShipments();
        try
        {
            await Until(() => Task.FromResult(_app.Asked.Count == 8));
            // The ninth check waits for one of the eight to finish.
            await Task.Delay(250);
            await ClearMessagesPage();
        }
        finally
        {
            _app.Hold.SetResult();
            await processing;
        }

        Assert.Equal(8, _app.Asked.Count);
    }

    [Fact]
    public async Task ProcessDueShipments_OrderClearedAndPlacedAgainWhileTheAppIsAsked_KeepsTheNewOrder()
    {
        _app.Hold = new TaskCompletionSource();
        _app.Answers.Enqueue(() => SendNotification(false));
        await _controller.Post(Order("order-29", _clock.Now, "4"));
        Task processing = _processor.ProcessDueShipments();
        await Until(() => Task.FromResult(!_app.Asked.IsEmpty));

        await ClearMessagesPage();
        var again = Order("order-29", _clock.Now, "4");
        again["sendersReference"] = "placed again";
        var order = Body(await _controller.Post(again));
        _app.Hold.SetResult();
        await processing;

        var shipment = await Shipment(ShipmentId(order));
        Assert.Equal("Order_Registered", shipment.GetProperty("status").GetString());
        Assert.Equal("placed again", shipment.GetProperty("sendersReference").GetString());
    }

    [Fact]
    public async Task ExecuteAsync_AppSlowToAnswer_HoldsUpOnlyItsOwnShipment()
    {
        _app.Hold = new TaskCompletionSource();
        Guid[] shipments =
        [
            ShipmentId(Body(await _controller.Post(Order("order-30", _clock.Now, "4")))),
            ShipmentId(Body(await _controller.Post(Order("order-31", _clock.Now, "4")))),
        ];

        await _processor.StartAsync(CancellationToken.None);
        try
        {
            await Until(async () => (await Task.WhenAll(shipments.Select(Status))).Contains("Order_Completed"));
            // The shipment still waiting for its answer is not asked again meanwhile.
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            Assert.Equal(2, _app.Asked.Count);
            Assert.Contains("Order_Registered", await Task.WhenAll(shipments.Select(Status)));
        }
        finally
        {
            _app.Hold.SetResult();
            await _processor.StopAsync(CancellationToken.None);
        }

        Assert.All(await Task.WhenAll(shipments.Select(Status)), status => Assert.Equal("Order_Completed", status));
    }

    [Fact]
    public async Task GetShipment_DueButNotYetProcessed_IsRegisteredAndAsksNothing()
    {
        var order = Body(await _controller.Post(Order("order-23", _clock.Now, "4")));

        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal("Order_Registered", shipment.GetProperty("status").GetString());
        Assert.Equal(0, shipment.GetProperty("recipients").GetArrayLength());
        Assert.Empty(_app.Asked);
    }

    [Fact]
    public async Task ProcessDueShipments_BeforeTheSendTime_AsksNothing()
    {
        var order = Body(await _controller.Post(Order("order-24", DateTimeOffset.UtcNow.AddMinutes(1), "4")));

        await _processor.ProcessDueShipments();

        Assert.Equal("Order_Registered", (await Shipment(ShipmentId(order))).GetProperty("status").GetString());
        Assert.Empty(_app.Asked);
    }

    [Fact]
    public async Task ExecuteAsync_AsksTheAppWithoutAnyoneReadingTheShipment()
    {
        var order = Body(await _controller.Post(Order("order-25", _clock.Now, "4")));

        await _processor.StartAsync(CancellationToken.None);
        try
        {
            await Until(() => Task.FromResult(!_app.Asked.IsEmpty));
        }
        finally
        {
            await _processor.StopAsync(CancellationToken.None);
        }

        Assert.Equal("Order_Completed", (await Shipment(ShipmentId(order))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task GetShipment_SendConditionNotMet_IsNotSent()
    {
        _app.Answers.Enqueue(() => SendNotification(false));
        var order = Body(await _controller.Post(Order("order-13", _clock.Now, "4")));

        await _processor.ProcessDueShipments();
        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal("Order_SendConditionNotMet", shipment.GetProperty("status").GetString());
        Assert.Equal(0, shipment.GetProperty("recipients").GetArrayLength());
        Assert.Single(_app.Asked);
    }

    [Fact]
    public async Task GetShipment_WithoutASendCondition_DoesNotAskTheApp()
    {
        var order = Body(
            await _controller.Post(
                Order("order-14", _clock.Now, "4", conditionEndpoint: "null")
            )
        );

        await _processor.ProcessDueShipments();
        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal("Order_Completed", shipment.GetProperty("status").GetString());
        Assert.Empty(_app.Asked);
    }

    [Fact]
    public async Task ProcessDueShipments_ReminderAfterTheInstanceNoLongerNeedsIt_IsNotSent()
    {
        // The app is asked at each shipment's send time, so its answer can change in between.
        _app.Answers.Enqueue(() => SendNotification(true));
        _app.Answers.Enqueue(() => SendNotification(false));
        var request = Order("order-15", _clock.Now, "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        var order = Body(await _controller.Post(request));

        await _processor.ProcessDueShipments();
        _clock.Now = _clock.Now.AddDays(7);
        await _processor.ProcessDueShipments();
        var notification = await Shipment(ShipmentId(order));
        var reminder = await Shipment(ReminderShipmentId(order));

        Assert.Equal("Order_Completed", notification.GetProperty("status").GetString());
        Assert.Equal("Order_SendConditionNotMet", reminder.GetProperty("status").GetString());
        Assert.Equal(2, _app.Asked.Count);
    }

    private static Func<HttpResponseMessage> UnansweredBy(string kind) =>
        kind switch
        {
            "unreachable" => () => throw new HttpRequestException("Connection refused"),
            "server error" => () => Respond(HttpStatusCode.InternalServerError, "{}"),
            "no flag" => () => Respond(HttpStatusCode.OK, "{}"),
            "not JSON" => () => Respond(HttpStatusCode.OK, "<html></html>"),
            _ => () => Respond(HttpStatusCode.OK, """{ "sendNotification": "yes" }"""),
        };

    [Theory]
    [InlineData("unreachable")]
    [InlineData("server error")]
    [InlineData("no flag")]
    [InlineData("not JSON")]
    [InlineData("flag not a boolean")]
    public async Task ProcessDueShipments_SendConditionUnanswered_IsRetriedThenSentRegardless(string unanswered)
    {
        _app.Answers.Enqueue(UnansweredBy(unanswered));
        _app.Answers.Enqueue(UnansweredBy(unanswered));
        var order = Body(await _controller.Post(Order("order-16", _clock.Now, "4")));

        await _processor.ProcessDueShipments();
        var first = await Shipment(ShipmentId(order));
        await _processor.ProcessDueShipments();
        var second = await Shipment(ShipmentId(order));
        await _processor.ProcessDueShipments();

        Assert.Equal("Order_Retrying", first.GetProperty("status").GetString());
        Assert.Equal(0, first.GetProperty("recipients").GetArrayLength());
        Assert.Equal("Order_Completed", second.GetProperty("status").GetString());
        Assert.Equal(2, second.GetProperty("recipients").GetArrayLength());
        Assert.Equal(2, _app.Asked.Count);
    }

    [Fact]
    public async Task ProcessDueShipments_SendConditionAnsweredOnRetry_KeepsThatAnswer()
    {
        _app.Answers.Enqueue(UnansweredBy("unreachable"));
        _app.Answers.Enqueue(() => SendNotification(false));
        var order = Body(await _controller.Post(Order("order-17", _clock.Now, "4")));

        await _processor.ProcessDueShipments();
        await _processor.ProcessDueShipments();
        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal("Order_SendConditionNotMet", shipment.GetProperty("status").GetString());
    }

    [Theory]
    // Notifications refuses a send condition that is not an absolute http or https URL.
    [InlineData("\"not a url\"")]
    [InlineData("\"/ttd/app/api/v1/notification-webhook-listener/1337/abc\"")]
    [InlineData("\"ftp://local.altinn.cloud/condition\"")]
    [InlineData("42")]
    public async Task Post_UnusableConditionEndpoint_IsRefusedAndStoresNothing(string conditionEndpoint)
    {
        var onTheOrder = Order("order-18", DateTimeOffset.UtcNow, "4", conditionEndpoint: conditionEndpoint);
        var onAReminder = Order("order-18", DateTimeOffset.UtcNow, "4");
        var reminder = Reminder(SevenDaysLater);
        reminder["conditionEndpoint"] = JsonNode.Parse(conditionEndpoint);
        onAReminder["reminders"] = new JsonArray(reminder);

        Assert.IsType<BadRequestObjectResult>(await _controller.Post(onTheOrder));
        Assert.IsType<BadRequestObjectResult>(await _controller.Post(onAReminder));

        Assert.Empty(await MessagesPageOrdersBySendTime());
    }

    [Theory]
    // Whoever places an order picks the URL, so Localtest calls only an app it routes to.
    [InlineData("http://example.com/condition")]
    [InlineData("http://local.altinn.cloud:8000/ttd/other-app/api/v1/notification-webhook-listener/1337/abc?code=token")]
    public async Task ProcessDueShipments_SendConditionNotAtARunningApp_IsNotAskedAndSentRegardless(string conditionEndpoint)
    {
        var order = Body(
            await _controller.Post(
                Order("order-19", _clock.Now, "4", conditionEndpoint: $"\"{conditionEndpoint}\"")
            )
        );

        await _processor.ProcessDueShipments();
        var first = await Shipment(ShipmentId(order));
        await _processor.ProcessDueShipments();
        var second = await Shipment(ShipmentId(order));

        Assert.Equal("Order_Retrying", first.GetProperty("status").GetString());
        Assert.Equal("Order_Completed", second.GetProperty("status").GetString());
        Assert.Empty(_app.Asked);
    }

    [Fact]
    public async Task Clear_RemovesTheOrderChains_SoTheAppCanOrderAgain()
    {
        var request = Order("order-20", _clock.Now, "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        var order = Body(await _controller.Post(request));

        await ClearMessagesPage();

        Assert.IsType<NotFoundResult>(await _controller.GetShipment(ShipmentId(order)));
        await _processor.ProcessDueShipments();
        Assert.Empty(_app.Asked);
        var again = Order("order-20", _clock.Now, "4");
        again["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        Assert.IsType<CreatedResult>(await _controller.Post(again));
        Assert.Equal(2, (await MessagesPageOrdersBySendTime()).Count);
        // Whoever still follows the cleared order does not get the new one's status.
        Assert.IsType<NotFoundResult>(await _controller.GetShipment(ShipmentId(order)));
    }

    [Fact]
    public async Task Post_OrderNotStored_LeavesNothingForARetryThatDiffers()
    {
        // A file where the idempotency records belong fails the last write, after the shipments are written.
        string recordsFolder = Path.Join(_storagePath, "notifications", "future-orders");
        Directory.CreateDirectory(Path.GetDirectoryName(recordsFolder)!);
        await File.WriteAllTextAsync(recordsFolder, "");
        var request = Order("order-21", _clock.Now, "4");
        request["reminders"] = new JsonArray(Reminder($"\"requestedSendTime\": \"{_clock.Now:O}\","));
        await Assert.ThrowsAnyAsync<IOException>(() => _controller.Post(request));

        Assert.Empty(await MessagesPageOrdersBySendTime());
        await _processor.ProcessDueShipments();
        Assert.Empty(_app.Asked);

        File.Delete(recordsFolder);
        Assert.IsType<CreatedResult>(await _controller.Post(Order("order-21", DateTimeOffset.UtcNow, "4")));
        Assert.Single(await MessagesPageOrdersBySendTime());
    }

    [Theory]
    // Notifications refuses these, so Localtest must not take them, nor fail on them.
    [InlineData("reminders not a list")]
    [InlineData("reminder not an object")]
    [InlineData("reminder without a recipient")]
    [InlineData("empty recipient")]
    [InlineData("two recipients")]
    [InlineData("recipient not an object")]
    [InlineData("idempotencyId not text")]
    [InlineData("sendersReference not text")]
    [InlineData("person without a national identity number")]
    [InlineData("organization number not 9 digits")]
    [InlineData("email settings not an object")]
    [InlineData("email subject empty")]
    [InlineData("SMS channel without SMS settings")]
    [InlineData("unknown channel schema")]
    [InlineData("email address without email settings")]
    public async Task Post_MalformedOrder_IsRefusedAndStoresNothing(string malformed)
    {
        var request = Order("order-22", DateTimeOffset.UtcNow, "4");
        var reminder = Reminder(SevenDaysLater).AsObject();
        request["reminders"] = new JsonArray(reminder);
        switch (malformed)
        {
            case "reminders not a list":
                request["reminders"] = JsonNode.Parse("{}");
                break;
            case "reminder not an object":
                request["reminders"] = JsonNode.Parse("[42]");
                break;
            case "reminder without a recipient":
                reminder.Remove("recipient");
                break;
            case "empty recipient":
                request["recipient"] = JsonNode.Parse("{}");
                break;
            case "two recipients":
                request["recipient"]!["recipientEmail"] = JsonNode.Parse("""{ "emailAddress": "ola@example.com" }""");
                break;
            case "recipient not an object":
                request["recipient"] = JsonNode.Parse("""{ "recipientEmail": "ola@example.com" }""");
                break;
            case "idempotencyId not text":
                request["idempotencyId"] = JsonNode.Parse("22");
                break;
            case "person without a national identity number":
                Person(request).Remove("nationalIdentityNumber");
                break;
            case "organization number not 9 digits":
                request["recipient"] = JsonNode.Parse(
                    """{ "recipientOrganization": { "orgNumber": "12345", "emailSettings": { "subject": "S", "body": "B" } } }"""
                );
                break;
            case "email settings not an object":
                Person(request)["emailSettings"] = "Hello";
                break;
            case "email subject empty":
                Person(request)["emailSettings"]!["subject"] = " ";
                break;
            case "SMS channel without SMS settings":
                Person(request)["channelSchema"] = "Sms";
                Person(request).Remove("smsSettings");
                break;
            case "unknown channel schema":
                Person(request)["channelSchema"] = 7;
                break;
            case "email address without email settings":
                request["recipient"] = JsonNode.Parse("""{ "recipientEmail": { "emailAddress": "ola@example.com" } }""");
                break;
            default:
                request["sendersReference"] = JsonNode.Parse("22");
                break;
        }

        Assert.IsType<BadRequestObjectResult>(await _controller.Post(request));

        Assert.Empty(await MessagesPageOrdersBySendTime());
    }

    private static JsonObject Person(JsonObject order) => order["recipient"]!["recipientPerson"]!.AsObject();

    [Theory]
    // Each kind of recipient, with what it needs, and a channel schema by name in any case.
    [InlineData("""{ "recipientEmail": { "emailAddress": "ola@example.com", "emailSettings": { "subject": "S", "body": "B" } } }""")]
    [InlineData("""{ "recipientSms": { "phoneNumber": "+4799999999", "smsSettings": { "body": "B" } } }""")]
    [InlineData("""{ "recipientOrganization": { "orgNumber": "313725138", "channelSchema": "emailandsms", "emailSettings": { "subject": "S", "body": "B" }, "smsSettings": { "body": "B" } } }""")]
    public async Task Post_EachKindOfRecipient_IsTaken(string recipient)
    {
        var request = Order("order-32", DateTimeOffset.UtcNow, "4");
        request["recipient"] = JsonNode.Parse(recipient);

        Assert.IsType<CreatedResult>(await _controller.Post(request));
    }

    [Fact]
    public async Task GetShipment_Unknown_IsNotFound()
    {
        Assert.IsType<NotFoundResult>(await _controller.GetShipment(Guid.NewGuid()));
    }
}
