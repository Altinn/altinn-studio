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

    private readonly string _storagePath = Path.Join(Path.GetTempPath(), $"localtest-future-orders-{Guid.NewGuid():N}");
    private readonly AppStub _app = new();
    private readonly Clock _clock = new();
    private readonly LocalFutureOrdersController _controller;
    private readonly LocalShipmentProcessor _processor;

    public LocalFutureOrdersControllerTests()
    {
        _controller = Controller(_storagePath + Path.DirectorySeparatorChar);
        _processor = new LocalShipmentProcessor(
            Settings(_storagePath + Path.DirectorySeparatorChar),
            new LocalSendConditionClient(_app, Topology("ttd/app"), NullLogger<LocalSendConditionClient>.Instance),
            _clock,
            NullLogger<LocalShipmentProcessor>.Instance
        );
    }

    private LocalFutureOrdersController Controller(string storageBasePath) => new(Settings(storageBasePath), _clock);

    private static IOptions<LocalPlatformSettings> Settings(string storageBasePath) =>
        Options.Create(new LocalPlatformSettings { LocalTestingStorageBasePath = storageBasePath });

    /// <summary>The time Localtest sees. It stands still unless a test moves it.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Localtest's routes with the given apps running, as studioctl registers them.</summary>
    private static BoundTopologyIndexAccessor Topology(params string[] appIds)
    {
        var config = new BoundTopologyConfig
        {
            Version = 1,
            Routes =
            [
                .. appIds.Select(
                    (appId, index) =>
                        new BoundTopologyRoute
                        {
                            Component = "app",
                            Enabled = true,
                            Destination = new BoundTopologyDestination
                            {
                                Kind = "http",
                                Location = "host",
                                Url = $"http://host.test:{5005 + index}",
                            },
                            Match = new BoundTopologyRouteMatch { Host = "local.altinn.cloud", PathPrefix = $"/{appId}" },
                            Metadata =
                            [
                                new BoundTopologyMetadataEntry { Key = BoundTopologyMetadataKeys.AppId, Value = appId },
                            ],
                        }
                ),
            ],
        };
        var monitor = new Mock<IOptionsMonitor<BoundTopologyConfig>>();
        monitor.Setup(m => m.Get(It.IsAny<string?>())).Returns(config);
        return new BoundTopologyIndexAccessor(monitor.Object, new BoundTopologyOptions());
    }

    /// <summary>
    /// The app's send condition. It says send unless told otherwise, and records each time it is asked.
    /// </summary>
    private sealed class AppStub : HttpMessageHandler, IHttpClientFactory
    {
        public Queue<Func<HttpResponseMessage>> Answers { get; } = [];

        public List<Uri> Asked { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            return Task.FromResult(Answers.TryDequeue(out var answer) ? answer() : SendNotification(true));
        }
    }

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
            await _controller.Post(Order(Guid.NewGuid().ToString(), DateTimeOffset.UtcNow.AddMinutes(-1), channel, subject))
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
        var request = Order("order-4", DateTimeOffset.UtcNow.AddMinutes(-1), "4");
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
    // Seven days after these send times, measured from the send time rather than from when the order was placed.
    [InlineData(-8, "Order_Completed", 2)]
    [InlineData(-6, "Order_Registered", 0)]
    public async Task GetShipment_ReminderWithDelayDays_CountsFromTheOrdersSendTime(
        int orderSendTimeInDays,
        string expectedStatus,
        int expectedRecipients
    )
    {
        var request = Order("order-5", DateTimeOffset.UtcNow.AddDays(orderSendTimeInDays), "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        var order = Body(await _controller.Post(request));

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
    // An explicit send time stands on its own, on either side of the order's.
    [InlineData(60, -1, "Order_Completed")]
    [InlineData(-1, 60, "Order_Registered")]
    public async Task GetShipment_ReminderWithRequestedSendTime_KeepsThatTime(
        int orderSendTimeInMinutes,
        int reminderSendTimeInMinutes,
        string expectedStatus
    )
    {
        var request = Order("order-7", DateTimeOffset.UtcNow.AddMinutes(orderSendTimeInMinutes), "4");
        var reminderSendTime = DateTimeOffset.UtcNow.AddMinutes(reminderSendTimeInMinutes);
        request["reminders"] = new JsonArray(Reminder($"\"requestedSendTime\": \"{reminderSendTime:O}\","));

        var order = Body(await _controller.Post(request));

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
            await _controller.Post(ExternalIdentityOrder(DateTimeOffset.UtcNow.AddMinutes(-1), channelSchema))
        );

        await _processor.ProcessDueShipments();

        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal(
            expectedChannelStatuses,
            shipment.GetProperty("recipients").EnumerateArray().Select(r => r.GetProperty("status").GetString())
        );
    }

    [Fact]
    public async Task Post_UnreadableRequestedSendTime_IsRefused()
    {
        var request = Order("order-9", DateTimeOffset.UtcNow, "4");
        request["requestedSendTime"] = JsonNode.Parse("\"next week\"");

        Assert.IsType<BadRequestObjectResult>(await _controller.Post(request));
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
    public async Task ProcessDueShipments_AsksTheAppOnceAtTheUrlItGave()
    {
        var order = Body(await _controller.Post(Order("order-12", DateTimeOffset.UtcNow.AddMinutes(-1), "4")));

        await _processor.ProcessDueShipments();
        await _processor.ProcessDueShipments();
        var shipment = await Shipment(ShipmentId(order));

        Assert.Equal("Order_Completed", shipment.GetProperty("status").GetString());
        Assert.Equal([new Uri(ConditionEndpoint)], _app.Asked);
    }

    [Fact]
    public async Task GetShipment_DueButNotYetProcessed_IsRegisteredAndAsksNothing()
    {
        var order = Body(await _controller.Post(Order("order-23", DateTimeOffset.UtcNow.AddMinutes(-1), "4")));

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
        var order = Body(await _controller.Post(Order("order-25", DateTimeOffset.UtcNow.AddMinutes(-1), "4")));

        await _processor.StartAsync(CancellationToken.None);
        try
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (_app.Asked.Count == 0 && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(50);
            }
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
        var order = Body(await _controller.Post(Order("order-13", DateTimeOffset.UtcNow.AddMinutes(-1), "4")));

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
                Order("order-14", DateTimeOffset.UtcNow.AddMinutes(-1), "4", conditionEndpoint: "null")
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
        var request = Order("order-15", _clock.Now.AddMinutes(-1), "4");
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
        var order = Body(await _controller.Post(Order("order-16", DateTimeOffset.UtcNow.AddMinutes(-1), "4")));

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
        var order = Body(await _controller.Post(Order("order-17", DateTimeOffset.UtcNow.AddMinutes(-1), "4")));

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
                Order("order-19", DateTimeOffset.UtcNow.AddMinutes(-1), "4", conditionEndpoint: $"\"{conditionEndpoint}\"")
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
        var request = Order("order-20", DateTimeOffset.UtcNow.AddMinutes(-1), "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        var order = Body(await _controller.Post(request));

        var settings = Settings(_storagePath + Path.DirectorySeparatorChar);
        using (var repository = new LocalCorrespondenceRepository(settings, NullLogger<LocalCorrespondenceRepository>.Instance))
        {
            await new MessagesController(repository, settings).Clear();
        }

        Assert.IsType<NotFoundResult>(await _controller.GetShipment(ShipmentId(order)));
        await _processor.ProcessDueShipments();
        Assert.Empty(_app.Asked);
        var again = Order("order-20", DateTimeOffset.UtcNow.AddMinutes(-1), "4");
        again["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        Assert.IsType<CreatedResult>(await _controller.Post(again));
        Assert.Equal(2, (await MessagesPageOrdersBySendTime()).Count);
    }

    [Fact]
    public async Task Post_OrderNotStored_RetryListsTheOrderOnce()
    {
        // A file where the idempotency records belong fails the last write, after the shipments are written.
        string recordsFolder = Path.Join(_storagePath, "notifications", "future-orders");
        Directory.CreateDirectory(Path.GetDirectoryName(recordsFolder)!);
        await File.WriteAllTextAsync(recordsFolder, "");
        var request = Order("order-21", DateTimeOffset.UtcNow, "4");
        request["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        await Assert.ThrowsAnyAsync<IOException>(() => _controller.Post(request));
        File.Delete(recordsFolder);

        var retry = Order("order-21", DateTimeOffset.UtcNow, "4");
        retry["reminders"] = new JsonArray(Reminder(SevenDaysLater));
        Assert.IsType<CreatedResult>(await _controller.Post(retry));

        Assert.Equal(2, (await MessagesPageOrdersBySendTime()).Count);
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
            default:
                request["sendersReference"] = JsonNode.Parse("22");
                break;
        }

        Assert.IsType<BadRequestObjectResult>(await _controller.Post(request));

        Assert.Empty(await MessagesPageOrdersBySendTime());
    }

    [Fact]
    public async Task GetShipment_Unknown_IsNotFound()
    {
        Assert.IsType<NotFoundResult>(await _controller.GetShipment(Guid.NewGuid()));
    }
}
