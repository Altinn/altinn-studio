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
/// A shipment is registered until its requested send time has passed and, if it has a send condition,
/// <see cref="LocalShipmentProcessor"/> has asked the app whether it should still go out, as Notifications does. It
/// goes no further when the app says no. A shipment that goes out is delivered on every channel the order asked for,
/// unless the order's text contains one of these markers, which pick another outcome:
/// <list type="bullet">
/// <item><c>localtest:failed</c>: the email bounces and the SMS goes to an invalid number.</item>
/// <item><c>localtest:reserved</c>: the recipient has reserved themselves against notifications.</item>
/// <item><c>localtest:pending</c>: the shipment never gets a final status.</item>
/// </list>
/// </remarks>
[ApiController]
public class LocalFutureOrdersController(IOptions<LocalPlatformSettings> settings, TimeProvider time) : ControllerBase
{
    internal const string ConditionMet = "met";
    internal const string ConditionNotMet = "notMet";
    internal const string ConditionInconclusive = "inconclusive";

    /// <summary>
    /// Held while order chains are written, cleared, or given the app's answer, so none of these sees another half
    /// done.
    /// </summary>
    private static readonly SemaphoreSlim _storageLock = new(1, 1);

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
        DateTimeOffset now = time.GetUtcNow();
        if (ReadOrder(request, now, out string idempotencyId, out List<PlannedShipment> planned) is { } refused)
        {
            return BadRequest(refused);
        }

        await _storageLock.WaitAsync();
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
            Guid registration = Guid.NewGuid();
            List<StoredShipment> shipments =
            [
                .. planned.Select(
                    (shipment, i) =>
                        new StoredShipment(
                            Guid.NewGuid(),
                            shipment.Type,
                            shipment.SendersReference,
                            shipment.SendTime,
                            Channels(shipment.Recipient),
                            outcome,
                            idempotencyId,
                            registration,
                            shipment.ConditionEndpoint,
                            Address: Address(shipment.Recipient)
                        )
                ),
            ];

            var response = new OrderResponse(
                Guid.NewGuid(),
                new ShipmentReference(shipments[0].ShipmentId, shipments[0].SendersReference),
                [.. shipments.Skip(1).Select(s => new ShipmentReference(s.ShipmentId, s.SendersReference))]
            );

            List<FileInfo> written = [];
            try
            {
                for (int i = 0; i < shipments.Count; i++)
                {
                    FileInfo shipmentFile = ShipmentFile(shipments[i].ShipmentId);
                    FileInfo messagesPageFile = MessagesPageFile(shipments[i].ShipmentId);
                    written.AddRange([shipmentFile, messagesPageFile]);
                    await Write(shipmentFile, shipments[i]);
                    await Write(messagesPageFile, MessagesPageOrder(shipments[i], planned[i].Recipient, now));
                }
                // Last, since a repeated idempotency id returns this order: it must not name shipments never written.
                await Write(orderFile, new StoredOrder(response, registration));
            }
            catch
            {
                // Notifications registers nothing when an order fails, and a retry may differ, so nothing is left.
                foreach (FileInfo file in written)
                {
                    DeleteIfPossible(file);
                }
                throw;
            }

            return Created($"notifications/api/v1/future/orders/{response.NotificationOrderId}", response);
        }
        finally
        {
            _storageLock.Release();
        }
    }

    /// <summary>
    /// Reads an order chain into its shipments, the notification first. Returns why Notifications would refuse the
    /// order, or <c>null</c> when it takes it.
    /// </summary>
    private static string? ReadOrder(
        JsonObject request,
        DateTimeOffset now,
        out string idempotencyId,
        out List<PlannedShipment> shipments
    )
    {
        idempotencyId = string.Empty;
        shipments = [];
        if (!TryReadText(request["idempotencyId"], out string? id) || string.IsNullOrWhiteSpace(id))
        {
            return "The order needs an idempotencyId.";
        }
        idempotencyId = id;

        if (ReadShipment(request, "Notification", now, now, out PlannedShipment? notification) is { } refused)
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
            if (ReadShipment(reminder, "Reminder", now, notification!.SendTime, out PlannedShipment? planned) is { } refusedReminder)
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
    /// <param name="now">When the order arrived. Notifications refuses a send time before it.</param>
    /// <param name="orderSendTime">
    /// When the notification goes out: what a reminder's delay counts from, and the notification's own send time when
    /// it leaves it out.
    /// </param>
    private static string? ReadShipment(
        JsonNode? node,
        string type,
        DateTimeOffset now,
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
                return "A reminder needs either delayDays, a number of days from 1, or requestedSendTime, a date and time with a time zone, but not both.";
            }
        }
        else if (!TryReadSendTime(request["requestedSendTime"], out sendTime))
        {
            return "requestedSendTime must be a date and time with a time zone, such as 2026-11-10T12:00:00Z.";
        }

        if (sendTime < now)
        {
            return type == "Reminder"
                ? "The reminder's requestedSendTime has passed."
                : "requestedSendTime has passed. Leave it out to send the notification now.";
        }

        if (request["recipient"] is not JsonObject recipient)
        {
            return $"The {type.ToLowerInvariant()} needs a recipient with exactly one of {string.Join(", ", _recipientKinds)}.";
        }

        if (RecipientRefusal(recipient) is { } refusedRecipient)
        {
            return $"The {type.ToLowerInvariant()}'s recipient: {refusedRecipient}";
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

    /// <summary>
    /// Why Notifications' recipient validators would refuse the recipient, or <c>null</c> when they take it. This
    /// checks what each kind of recipient needs and the texts its channels need, but not formats such as a national
    /// identity number's check digits or an email address.
    /// </summary>
    private static string? RecipientRefusal(JsonObject recipient)
    {
        string[] kinds = [.. _recipientKinds.Where(kind => recipient[kind] is not null)];
        if (kinds.Length != 1)
        {
            return $"it must be exactly one of {string.Join(", ", _recipientKinds)}.";
        }

        if (recipient[kinds[0]] is not JsonObject details)
        {
            return $"{kinds[0]} must be an object.";
        }

        return kinds[0] switch
        {
            "recipientEmail" => RequiredText(details, "emailAddress") ?? EmailSettingsRefusal(details["emailSettings"], true),
            "recipientSms" => RequiredText(details, "phoneNumber") ?? SmsSettingsRefusal(details["smsSettings"], true),
            "recipientPerson" => RequiredText(details, "nationalIdentityNumber") ?? OwnerRefusal(details),
            "recipientOrganization" => OrganizationNumberRefusal(details) ?? OwnerRefusal(details),
            _ => RequiredText(details, "externalIdentity") ?? OwnerRefusal(details),
        };
    }

    /// <summary>
    /// What a person, organization or external identity needs: a known channel schema, which is email when left out,
    /// and the texts of each channel it may use.
    /// </summary>
    private static string? OwnerRefusal(JsonObject owner)
    {
        string? schema = ChannelSchema(owner);
        if (owner["channelSchema"] is not null && schema is null)
        {
            return $"channelSchema must be one of {string.Join(", ", _channelSchemas)}, or its position among them.";
        }

        return EmailSettingsRefusal(owner["emailSettings"], schema is null or not "Sms")
            ?? SmsSettingsRefusal(owner["smsSettings"], schema is not (null or "Email"));
    }

    private static string? EmailSettingsRefusal(JsonNode? settings, bool required) =>
        settings switch
        {
            null => required ? "emailSettings are needed for the channel schema." : null,
            JsonObject email => RequiredText(email, "subject") ?? RequiredText(email, "body"),
            _ => "emailSettings must be an object.",
        };

    private static string? SmsSettingsRefusal(JsonNode? settings, bool required) =>
        settings switch
        {
            null => required ? "smsSettings are needed for the channel schema." : null,
            JsonObject sms => RequiredText(sms, "body"),
            _ => "smsSettings must be an object.",
        };

    private static string? OrganizationNumberRefusal(JsonObject organization) =>
        TryReadText(organization["orgNumber"], out string? number) && number is { Length: 9 } && number.All(char.IsAsciiDigit)
            ? null
            : "orgNumber must be 9 digits.";

    private static string? RequiredText(JsonObject owner, string name) =>
        TryReadText(owner[name], out string? text) && !string.IsNullOrWhiteSpace(text) ? null : $"{name} must be text, and not empty.";

    /// <summary>
    /// The shipment's status, and each channel's once it goes out. Reading it asks the app nothing: the status follows
    /// the send time and what <see cref="LocalShipmentProcessor"/> recorded.
    /// </summary>
    [HttpGet("notifications/api/v1/future/shipment/{id:guid}")]
    [Produces("application/json")]
    public async Task<IActionResult> GetShipment(Guid id)
    {
        if (
            await ReadIfExists<StoredShipment>(ShipmentFile(id)) is not { } shipment
            || !await IsRegistered(settings.Value, shipment)
        )
        {
            return NotFound();
        }

        DateTimeOffset now = time.GetUtcNow();
        string status;
        object[] recipients = [];
        if (now < shipment.RequestedSendTime || shipment is { ConditionEndpoint: not null, SendCondition: null })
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
                    destination = shipment.Address ?? (channel == "Email" ? "localtest@altinn.no" : "+4799999999"),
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
    /// Whether the shipment belongs to an order that was stored in full, rather than to a registration that failed
    /// halfway or was replaced since.
    /// </summary>
    internal static async Task<bool> IsRegistered(LocalPlatformSettings settings, StoredShipment shipment) =>
        await ReadIfExists<StoredOrder>(OrderFile(settings, shipment.IdempotencyId)) is { } order
        && order.Registration == shipment.Registration;

    /// <summary>
    /// Whether the Messages page lists the order in this file: always for an order of the older API, and for a
    /// shipment of an order chain once that order is stored in full.
    /// </summary>
    internal static async Task<bool> IsListed(LocalPlatformSettings settings, FileInfo messagesPageFile)
    {
        var shipmentFile = new FileInfo(Path.Combine(ShipmentsFolder(settings).FullName, messagesPageFile.Name));
        return await ReadIfExists<StoredShipment>(shipmentFile) is not { } shipment
            || await IsRegistered(settings, shipment);
    }

    /// <summary>
    /// Records the app's answer on the shipment it was asked for. The order may have been cleared from the Messages
    /// page, and placed again, while the app was asked; the answer is then not for the shipment stored now.
    /// </summary>
    internal static async Task RecordSendCondition(FileInfo file, StoredShipment asked, string answer)
    {
        await _storageLock.WaitAsync();
        try
        {
            if (!System.IO.File.Exists(file.FullName))
            {
                return;
            }

            StoredShipment current = await Read<StoredShipment>(file);
            if (current.Registration == asked.Registration && current.SendCondition == asked.SendCondition)
            {
                await Write(file, current with { SendCondition = answer });
            }
        }
        finally
        {
            _storageLock.Release();
        }
    }

    /// <summary>
    /// Deletes the order chains with their shipments, and the Messages page's copy of every notification order, as
    /// the page's Clear button does.
    /// </summary>
    internal static async Task ClearOrders(LocalPlatformSettings settings)
    {
        await _storageLock.WaitAsync();
        try
        {
            foreach (string folder in new[] { "orders", "shipments", "future-orders" })
            {
                var directory = new DirectoryInfo(Path.Combine(StoragePath(settings), folder));
                if (directory.Exists)
                {
                    foreach (FileInfo file in directory.GetFiles("*.json"))
                    {
                        file.Delete();
                    }
                }
            }
        }
        finally
        {
            _storageLock.Release();
        }
    }

    private static void DeleteIfPossible(FileInfo file)
    {
        try
        {
            file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The failure that got here is the one to report.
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
    /// The email address or phone number of a recipient given by address, or <c>null</c> for one Notifications looks
    /// the address up for.
    /// </summary>
    private static string? Address(JsonObject recipient) =>
        recipient["recipientEmail"]?["emailAddress"]?.ToString() ?? recipient["recipientSms"]?["phoneNumber"]?.ToString();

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
        string? address = Address(recipient);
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
    /// A recipient's channel schema by name, or <c>null</c> when it is left out or unknown. Notifications reads its
    /// <c>NotificationChannelExt</c> from the name in any case, or from the position, which the app libraries send,
    /// so this does the same.
    /// </summary>
    private static string? ChannelSchema(JsonNode? owner)
    {
        if (owner?["channelSchema"] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue(out int number))
        {
            return number >= 0 && number < _channelSchemas.Length ? _channelSchemas[number] : null;
        }

        return value.TryGetValue(out string? name)
            ? _channelSchemas.FirstOrDefault(schema => schema.Equals(name, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    /// <summary>
    /// When a reminder goes out, as Notifications works it out: <c>delayDays</c> counts from the order's send time,
    /// and <c>requestedSendTime</c> stands on its own. Notifications refuses a reminder with both, with neither, with
    /// less than a day's delay, or with a value of the wrong type or a time without a time zone, which is <c>null</c>
    /// here.
    /// </summary>
    private static DateTimeOffset? ReminderSendTime(JsonNode? reminder, DateTimeOffset orderSendTime) =>
        TryRead(reminder?["delayDays"], out int? delayDays)
        && TryReadSendTime(reminder?["requestedSendTime"], out DateTimeOffset? requestedSendTime)
            ? (delayDays, requestedSendTime) switch
            {
                (int days and >= 1, null) when days <= (DateTimeOffset.MaxValue - orderSendTime).TotalDays =>
                    orderSendTime.ToUniversalTime().AddDays(days),
                (null, DateTimeOffset sendTime) => sendTime,
                _ => null,
            }
            : null;

    /// <summary>
    /// Reads a send time that may be left out. <c>false</c> when it is there but is not a date and time with a time
    /// zone: Notifications reads one without as <see cref="DateTimeKind.Unspecified"/>, and refuses it.
    /// </summary>
    private static bool TryReadSendTime(JsonNode? node, out DateTimeOffset? sendTime)
    {
        sendTime =
            node is JsonValue json && json.TryGetValue(out DateTime read) && read.Kind != DateTimeKind.Unspecified
                ? new DateTimeOffset(read.ToUniversalTime())
                : null;
        return node is null || sendTime is not null;
    }

    /// <summary>
    /// Reads a property that may be left out. <c>false</c> when it is there but is not a <typeparamref name="T"/>.
    /// </summary>
    private static bool TryRead<T>(JsonNode? node, out T? value)
        where T : struct
    {
        value = node is JsonValue json && json.TryGetValue(out T read) ? read : null;
        return node is null || value is not null;
    }

    internal static async Task<T> Read<T>(FileInfo file) =>
        JsonSerializer.Deserialize<T>(await System.IO.File.ReadAllTextAsync(file.FullName), _serializerOptions)!;

    /// <summary>
    /// Reads the file, or returns <c>null</c> when it is not there. The Messages page's Clear button may delete it at
    /// any moment, so a check that it exists would not hold until the read.
    /// </summary>
    internal static async Task<T?> ReadIfExists<T>(FileInfo file)
        where T : class
    {
        try
        {
            return await Read<T>(file);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the whole file under a temporary name first. A write cut short then cannot leave a truncated order that
    /// fails every retry, and the Messages page never reads a partly written one.
    /// </summary>
    internal static async Task Write<T>(FileInfo file, T value)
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

    private FileInfo OrderFile(string idempotencyId) => OrderFile(settings.Value, idempotencyId);

    private static FileInfo OrderFile(LocalPlatformSettings settings, string idempotencyId) =>
        new(
            Path.Combine(
                StoragePath(settings),
                "future-orders",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyId))) + ".json"
            )
        );

    /// <summary>Where the Messages page reads orders from, one file per order.</summary>
    private FileInfo MessagesPageFile(Guid shipmentId) =>
        new(Path.Combine(StoragePath(), "orders", shipmentId + ".json"));

    private FileInfo ShipmentFile(Guid shipmentId) =>
        new(Path.Combine(ShipmentsFolder(settings.Value).FullName, shipmentId + ".json"));

    internal static DirectoryInfo ShipmentsFolder(LocalPlatformSettings settings) =>
        new(Path.Combine(StoragePath(settings), "shipments"));

    private string StoragePath() => StoragePath(settings.Value);

    /// <summary>
    /// Joined as <see cref="LocalTest.Controllers.MessagesController"/> does, so the page reads where orders are written.
    /// </summary>
    private static string StoragePath(LocalPlatformSettings settings) =>
        Path.Join(settings.LocalTestingStorageBasePath, settings.NotificationsStorageFolder);

    private sealed record PlannedShipment(
        string Type,
        string? SendersReference,
        DateTimeOffset SendTime,
        JsonObject Recipient,
        string? ConditionEndpoint
    );

    /// <param name="Registration">Which registration of the idempotency id this is, as its shipments name it.</param>
    private sealed record StoredOrder(OrderResponse Response, Guid Registration);

    /// <param name="IdempotencyId">The order's, which finds the order the shipment belongs to.</param>
    /// <param name="Registration">The registration of that order the shipment was written by.</param>
    /// <param name="SendCondition">
    /// Whether the app said the shipment should go out, or <c>inconclusive</c> when it gave no answer. <c>null</c>
    /// until the app is asked.
    /// </param>
    /// <param name="Address">
    /// The email address or phone number the order gave, for a recipient given by address. Localtest looks up no
    /// others, and reports a placeholder for them.
    /// </param>
    internal sealed record StoredShipment(
        Guid ShipmentId,
        string Type,
        string? SendersReference,
        DateTimeOffset RequestedSendTime,
        string[] Channels,
        string Outcome,
        string IdempotencyId,
        Guid Registration,
        string? ConditionEndpoint = null,
        string? SendCondition = null,
        string? Address = null
    );

    private sealed record OrderResponse(
        Guid NotificationOrderId,
        ShipmentReference Notification,
        ShipmentReference[] Reminders
    );

    private sealed record ShipmentReference(Guid ShipmentId, string? SendersReference);
}
