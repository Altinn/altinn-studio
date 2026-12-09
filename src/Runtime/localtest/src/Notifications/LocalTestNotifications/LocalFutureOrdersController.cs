using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using LocalTest.Configuration;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LocalTest.Notifications.LocalTestNotifications;

/// <summary>
/// A stand-in for Altinn Notifications' order chain API (<c>future/orders</c>) and its shipment status
/// (<c>future/shipment/{id}</c>). Unlike the rest of this emulation it is not copied from altinn-notifications: it
/// sends nothing, and only reports a status, so that an app can place an order and follow it up.
/// </summary>
/// <remarks>
/// A shipment has no status before its requested send time. Once that has passed, a shipment with a send condition
/// asks the app whether it should still go out, as Notifications does, and goes no further when the app says no. A
/// shipment that goes out is delivered on every channel the order asked for, unless the order's text contains one of
/// these markers, which pick another outcome:
/// <list type="bullet">
/// <item><c>localtest:failed</c>: the email bounces and the SMS goes to an invalid number.</item>
/// <item><c>localtest:reserved</c>: the recipient has reserved themselves against notifications.</item>
/// <item><c>localtest:pending</c>: the shipment never gets a final status.</item>
/// </list>
/// </remarks>
[ApiController]
public class LocalFutureOrdersController(
    IOptions<LocalPlatformSettings> settings,
    LocalSendConditionClient sendCondition
) : ControllerBase
{
    private const string ConditionMet = "met";
    private const string ConditionNotMet = "notMet";
    private const string ConditionInconclusive = "inconclusive";

    private static readonly SemaphoreSlim _lock = new(1, 1);

    private static readonly JsonSerializerOptions _serializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Registers an order chain: a notification and its reminders, one shipment each. A repeated idempotency id
    /// returns the order it registered first, as Notifications does.
    /// </summary>
    [HttpPost("notifications/api/v1/future/orders")]
    [Consumes("application/json")]
    [Produces("application/json")]
    public async Task<IActionResult> Post([FromBody] JsonObject request)
    {
        if (ReadOrder(request, out string idempotencyId, out List<PlannedShipment> planned) is { } refused)
        {
            return BadRequest(refused);
        }

        await _lock.WaitAsync();
        try
        {
            FileInfo orderFile = OrderFile(idempotencyId);
            if (orderFile.Exists)
            {
                return Ok((await Read<StoredOrder>(orderFile)).Response);
            }

            string text = request.ToJsonString();
            string outcome =
                text.Contains("localtest:failed", StringComparison.Ordinal) ? "failed"
                : text.Contains("localtest:reserved", StringComparison.Ordinal) ? "reserved"
                : text.Contains("localtest:pending", StringComparison.Ordinal) ? "pending"
                : "delivered";
            List<StoredShipment> shipments =
            [
                .. planned.Select(
                    (shipment, i) =>
                        new StoredShipment(
                            DerivedId(idempotencyId, $"shipment {i}"),
                            shipment.Type,
                            shipment.SendersReference,
                            shipment.SendTime,
                            Channels(shipment.Recipient),
                            outcome,
                            shipment.ConditionEndpoint
                        )
                ),
            ];

            var response = new OrderResponse(
                DerivedId(idempotencyId, "order"),
                new ShipmentReference(shipments[0].ShipmentId, shipments[0].SendersReference),
                [.. shipments.Skip(1).Select(s => new ShipmentReference(s.ShipmentId, s.SendersReference))]
            );

            DateTimeOffset created = DateTimeOffset.UtcNow;
            for (int i = 0; i < shipments.Count; i++)
            {
                await Write(ShipmentFile(shipments[i].ShipmentId), shipments[i]);
                await Write(MessagesPageFile(shipments[i].ShipmentId), MessagesPageOrder(shipments[i], planned[i].Recipient, created));
            }
            // Last, since a repeated idempotency id returns this order: it must not name shipments never written.
            await Write(orderFile, new StoredOrder(response));

            return Created($"notifications/api/v1/future/orders/{response.NotificationOrderId}", response);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Reads an order chain into its shipments, the notification first. Returns why Notifications would refuse the
    /// order, or <c>null</c> when it takes it.
    /// </summary>
    private static string? ReadOrder(JsonObject request, out string idempotencyId, out List<PlannedShipment> shipments)
    {
        idempotencyId = string.Empty;
        shipments = [];
        if (!TryReadText(request["idempotencyId"], out string? id) || string.IsNullOrWhiteSpace(id))
        {
            return "The order needs an idempotencyId.";
        }
        idempotencyId = id;

        if (ReadShipment(request, "Notification", DateTimeOffset.UtcNow, out PlannedShipment? notification) is { } refused)
        {
            return refused;
        }
        shipments.Add(notification!);

        JsonNode? reminders = request["reminders"];
        if (reminders is not null and not JsonArray)
        {
            return "reminders must be a list.";
        }

        foreach (JsonNode? reminder in reminders?.AsArray() ?? [])
        {
            if (ReadShipment(reminder, "Reminder", notification!.SendTime, out PlannedShipment? planned) is { } refusedReminder)
            {
                return refusedReminder;
            }
            shipments.Add(planned!);
        }

        return null;
    }

    /// <summary>
    /// Reads the notification or a reminder of an order chain. Returns why Notifications would refuse it, or
    /// <c>null</c> when it takes it.
    /// </summary>
    private static string? ReadShipment(
        JsonNode? node,
        string type,
        DateTimeOffset orderSendTime,
        out PlannedShipment? shipment
    )
    {
        shipment = null;
        if (node is not JsonObject request)
        {
            return $"The {type.ToLowerInvariant()} must be an object.";
        }

        DateTimeOffset? sendTime;
        if (type == "Reminder")
        {
            sendTime = ReminderSendTime(request, orderSendTime);
            if (sendTime is null)
            {
                return "A reminder needs either delayDays, a number of days from 1, or requestedSendTime, a date and time, but not both.";
            }
        }
        else if (!TryRead(request["requestedSendTime"], out sendTime))
        {
            return "requestedSendTime must be a date and time, such as 2026-11-10T12:00:00Z.";
        }

        if (request["recipient"] is not JsonObject recipient || !IsRecipient(recipient))
        {
            return $"The {type.ToLowerInvariant()} needs a recipient with exactly one of {string.Join(", ", _recipientKinds)}.";
        }

        if (!TryReadText(request["sendersReference"], out string? sendersReference))
        {
            return "sendersReference must be text.";
        }

        if (!TryReadConditionEndpoint(request["conditionEndpoint"], out string? conditionEndpoint))
        {
            return "conditionEndpoint must be an absolute http or https URL.";
        }

        shipment = new PlannedShipment(type, sendersReference, sendTime ?? orderSendTime, recipient, conditionEndpoint);
        return null;
    }

    private static readonly string[] _recipientKinds =
    [
        "recipientEmail",
        "recipientSms",
        "recipientPerson",
        "recipientOrganization",
        "recipientExternalIdentity",
    ];

    /// <summary>Notifications takes a recipient that is exactly one of its kinds.</summary>
    private static bool IsRecipient(JsonObject recipient) =>
        _recipientKinds.Count(kind => recipient[kind] is not null) == 1
        && _recipientKinds.Any(kind => recipient[kind] is JsonObject);

    /// <summary>
    /// An id that follows from the order's idempotency id, so a retry after a failed write writes the same files again
    /// rather than a second copy of the order.
    /// </summary>
    private static Guid DerivedId(string idempotencyId, string part) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{idempotencyId}\n{part}")).AsSpan(0, 16));

    /// <summary>
    /// The shipment's status, and each channel's once its requested send time has passed and it goes out.
    /// </summary>
    [HttpGet("notifications/api/v1/future/shipment/{id:guid}")]
    [Produces("application/json")]
    public async Task<IActionResult> GetShipment(Guid id)
    {
        FileInfo file = ShipmentFile(id);
        if (!file.Exists)
        {
            return NotFound();
        }

        var shipment = await Read<StoredShipment>(file);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now >= shipment.RequestedSendTime)
        {
            shipment = await CheckSendCondition(file, shipment);
        }

        string status;
        object[] recipients = [];
        if (now < shipment.RequestedSendTime)
        {
            status = "Order_Registered";
        }
        else if (shipment.SendCondition is ConditionNotMet)
        {
            status = "Order_SendConditionNotMet";
        }
        else if (shipment.SendCondition is ConditionInconclusive)
        {
            status = "Order_Retrying";
        }
        else
        {
            status = shipment.Outcome == "pending" ? "Order_Processing" : "Order_Completed";
            recipients =
            [
                .. shipment.Channels.Select(channel => new
                {
                    type = channel,
                    destination = channel == "Email" ? "localtest@altinn.no" : "+4799999999",
                    status = ChannelStatus(channel, shipment.Outcome),
                    lastUpdate = now,
                }),
            ];
        }

        return Ok(
            new
            {
                shipmentId = shipment.ShipmentId,
                sendersReference = shipment.SendersReference,
                type = shipment.Type,
                status,
                lastUpdate = now,
                recipients,
            }
        );
    }

    /// <summary>
    /// Asks the app whether the shipment should still go out, as Notifications does once the send time has passed.
    /// The first answer is kept, so the app is asked once. When the app cannot be asked, the shipment is retried:
    /// the next status read asks again, and if that fails too it goes out regardless, as in Notifications.
    /// </summary>
    private async Task<StoredShipment> CheckSendCondition(FileInfo file, StoredShipment shipment)
    {
        if (shipment.ConditionEndpoint is null || shipment.SendCondition is ConditionMet or ConditionNotMet)
        {
            return shipment;
        }

        string result = await sendCondition.ShouldSend(new Uri(shipment.ConditionEndpoint)) switch
        {
            true => ConditionMet,
            false => ConditionNotMet,
            null when shipment.SendCondition is ConditionInconclusive => ConditionMet,
            null => ConditionInconclusive,
        };

        await _lock.WaitAsync();
        try
        {
            // Another status read may have asked meanwhile; its answer stands.
            StoredShipment current = await Read<StoredShipment>(file);
            if (current.SendCondition != shipment.SendCondition)
            {
                return current;
            }

            current = current with { SendCondition = result };
            await Write(file, current);
            return current;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Reads a send condition that may be left out. Notifications refuses one that is not an absolute http or https
    /// URL, which is <c>false</c> here.
    /// </summary>
    private static bool TryReadConditionEndpoint(JsonNode? node, out string? endpoint)
    {
        endpoint = null;
        if (node is null)
        {
            return true;
        }

        if (
            TryReadText(node, out string? text)
            && Uri.IsWellFormedUriString(text, UriKind.Absolute)
            && new Uri(text!).Scheme is "http" or "https"
        )
        {
            endpoint = text;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads text that may be left out. <c>false</c> when it is there but is not text.
    /// </summary>
    private static bool TryReadText(JsonNode? node, out string? text)
    {
        text = node is JsonValue value && value.TryGetValue(out string? read) ? read : null;
        return node is null || text is not null;
    }

    private static string ChannelStatus(string channel, string outcome) =>
        (channel, outcome) switch
        {
            ("Email", "failed") => "Email_Failed_Bounced",
            ("SMS", "failed") => "SMS_Failed_InvalidRecipient",
            (_, "reserved") => $"{channel}_Failed_RecipientReserved",
            ("Email", "pending") => "Email_New",
            ("SMS", "pending") => "SMS_New",
            _ => $"{channel}_Delivered",
        };

    /// <summary>
    /// A recipient Notifications looks the address up for, which carries its own channel schema and texts. The other
    /// kinds of recipient are given by their address.
    /// </summary>
    private static JsonNode? Owner(JsonObject recipient) =>
        recipient["recipientPerson"] ?? recipient["recipientOrganization"] ?? recipient["recipientExternalIdentity"];

    /// <summary>
    /// The channels an order's recipient asked for: the channel schema of a person, organization or external
    /// identity, or the address given directly. A preferred channel counts as the one used.
    /// </summary>
    private static string[] Channels(JsonObject recipient)
    {
        if (recipient["recipientEmail"] is not null)
        {
            return ["Email"];
        }

        if (recipient["recipientSms"] is not null)
        {
            return ["SMS"];
        }

        return ChannelSchema(Owner(recipient)) switch
        {
            "Sms" or "SmsPreferred" => ["SMS"],
            "EmailAndSms" => ["Email", "SMS"],
            _ => ["Email"],
        };
    }

    /// <summary>
    /// A shipment as the Messages page reads the orders of the older <c>orders/email</c> and <c>orders/sms</c>
    /// API, so that it lists the notification beside them, with its own send time when it is a reminder.
    /// </summary>
    private static object MessagesPageOrder(StoredShipment shipment, JsonObject recipient, DateTimeOffset created)
    {
        JsonNode? owner = Owner(recipient);
        string? address =
            recipient["recipientEmail"]?["emailAddress"]?.ToString() ?? recipient["recipientSms"]?["phoneNumber"]?.ToString();
        JsonNode? email = owner?["emailSettings"] ?? recipient["recipientEmail"]?["emailSettings"];
        JsonNode? sms = owner?["smsSettings"] ?? recipient["recipientSms"]?["smsSettings"];

        var templates = new List<object>();
        if (shipment.Channels.Contains("Email") && email is not null)
        {
            templates.Add(new { subject = email["subject"]?.ToString(), body = email["body"]?.ToString() });
        }
        if (shipment.Channels.Contains("SMS") && sms is not null)
        {
            templates.Add(new { body = sms["body"]?.ToString() });
        }

        return new
        {
            id = shipment.ShipmentId,
            created,
            requestedSendTime = shipment.RequestedSendTime,
            notificationChannel = ChannelSchema(owner) ?? shipment.Channels[0],
            sendersReference = shipment.SendersReference,
            resourceId = owner?["resourceId"]?.ToString(),
            recipients = new[]
            {
                new
                {
                    nationalIdentityNumber = owner?["nationalIdentityNumber"]?.ToString(),
                    organizationNumber = owner?["orgNumber"]?.ToString(),
                    externalIdentity = owner?["externalIdentity"]?.ToString(),
                    addressInfo = address is null ? [] : new[] { new { emailAddress = address } },
                },
            },
            templates,
        };
    }

    private static readonly string[] _channelSchemas = ["Email", "Sms", "EmailPreferred", "SmsPreferred", "EmailAndSms"];

    /// <summary>
    /// A recipient's channel schema by name. The app libraries send it as a number, which Notifications reads as the
    /// position in its <c>NotificationChannelExt</c>, so this does the same.
    /// </summary>
    private static string? ChannelSchema(JsonNode? owner) =>
        owner?["channelSchema"] switch
        {
            JsonValue value when value.TryGetValue(out int number) && number >= 0 && number < _channelSchemas.Length =>
                _channelSchemas[number],
            JsonNode node => node.ToString(),
            null => null,
        };

    /// <summary>
    /// When a reminder goes out, as Notifications works it out: <c>delayDays</c> counts from the order's send time,
    /// and <c>requestedSendTime</c> stands on its own. Notifications refuses a reminder with both, with neither, with
    /// less than a day's delay, or with a value of the wrong type, which is <c>null</c> here.
    /// </summary>
    private static DateTimeOffset? ReminderSendTime(JsonNode? reminder, DateTimeOffset orderSendTime) =>
        TryRead(reminder?["delayDays"], out int? delayDays)
        && TryRead(reminder?["requestedSendTime"], out DateTimeOffset? requestedSendTime)
            ? (delayDays, requestedSendTime) switch
            {
                (int days and >= 1, null) when days <= (DateTimeOffset.MaxValue - orderSendTime).TotalDays =>
                    orderSendTime.ToUniversalTime().AddDays(days),
                (null, DateTimeOffset sendTime) => sendTime,
                _ => null,
            }
            : null;

    /// <summary>
    /// Reads a property that may be left out. <c>false</c> when it is there but is not a <typeparamref name="T"/>.
    /// </summary>
    private static bool TryRead<T>(JsonNode? node, out T? value)
        where T : struct
    {
        value = node is JsonValue json && json.TryGetValue(out T read) ? read : null;
        return node is null || value is not null;
    }

    /// <summary>
    /// Writes the whole file under a temporary name first. A write cut short then cannot leave a truncated order that
    /// fails every retry, and the Messages page never reads a partly written one.
    /// </summary>
    private static async Task<T> Read<T>(FileInfo file) =>
        JsonSerializer.Deserialize<T>(await System.IO.File.ReadAllTextAsync(file.FullName), _serializerOptions)!;

    private static async Task Write<T>(FileInfo file, T value)
    {
        file.Directory?.Create();
        string temporaryFile = $"{file.FullName}.{Guid.NewGuid():N}.tmp";
        try
        {
            await System.IO.File.WriteAllTextAsync(temporaryFile, JsonSerializer.Serialize(value, _serializerOptions));
            System.IO.File.Move(temporaryFile, file.FullName, overwrite: true);
        }
        finally
        {
            System.IO.File.Delete(temporaryFile);
        }
    }

    private FileInfo OrderFile(string idempotencyId) =>
        new(
            Path.Combine(
                StoragePath(),
                "future-orders",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyId))) + ".json"
            )
        );

    /// <summary>Where the Messages page reads orders from, one file per order.</summary>
    private FileInfo MessagesPageFile(Guid shipmentId) =>
        new(Path.Combine(StoragePath(), "orders", shipmentId + ".json"));

    private FileInfo ShipmentFile(Guid shipmentId) =>
        new(Path.Combine(StoragePath(), "shipments", shipmentId + ".json"));

    /// <summary>
    /// Joined as <see cref="LocalTest.Controllers.MessagesController"/> does, so the page reads where orders are written.
    /// </summary>
    private string StoragePath() =>
        Path.Join(settings.Value.LocalTestingStorageBasePath, settings.Value.NotificationsStorageFolder);

    private sealed record PlannedShipment(
        string Type,
        string? SendersReference,
        DateTimeOffset SendTime,
        JsonObject Recipient,
        string? ConditionEndpoint
    );

    private sealed record StoredOrder(OrderResponse Response);

    /// <param name="SendCondition">
    /// Whether the app said the shipment should go out, or <c>inconclusive</c> when it gave no answer. <c>null</c>
    /// until the app is asked.
    /// </param>
    private sealed record StoredShipment(
        Guid ShipmentId,
        string Type,
        string? SendersReference,
        DateTimeOffset RequestedSendTime,
        string[] Channels,
        string Outcome,
        string? ConditionEndpoint = null,
        string? SendCondition = null
    );

    private sealed record OrderResponse(
        Guid NotificationOrderId,
        ShipmentReference Notification,
        ShipmentReference[] Reminders
    );

    private sealed record ShipmentReference(Guid ShipmentId, string? SendersReference);
}
