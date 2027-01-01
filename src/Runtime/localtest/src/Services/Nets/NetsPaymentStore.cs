using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace LocalTest.Services.Nets;

/// <summary>Where a payment is in the fake Nets Easy.</summary>
public enum NetsPaymentState
{
    /// <summary>The app created it, and the payer has not paid.</summary>
    Created,

    /// <summary>The payer paid on the hosted payment page. The app asks Nets to charge at once, so it is charged.</summary>
    Paid,

    /// <summary>
    /// The payer cancelled on the hosted payment page. Nets has no such state, and the payer may still pay, as on
    /// Nets' page.
    /// </summary>
    Cancelled,

    /// <summary>The app terminated the payment. Nets terminates only a payment that is not charged.</summary>
    Terminated,
}

/// <summary>What happened when a payment moved, or was asked to move, to a state.</summary>
public enum NetsTransition
{
    Changed,
    Unchanged,
    Conflict,
}

/// <summary>A webhook the fake sent, and the status code the app answered or why it got none.</summary>
public sealed record NetsWebhookDelivery(
    DateTimeOffset At,
    string EventName,
    string Url,
    int? StatusCode,
    string? Error
);

/// <summary>
/// The payments the fake Nets Easy has created since Localtest started. They are kept in memory only, since a
/// payment is useful only while the instance that started it waits on its payment task.
/// </summary>
public sealed class NetsPaymentStore
{
    private readonly ConcurrentDictionary<string, NetsPayment> _payments = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Stores a payment for a create request the fake has validated.</summary>
    public NetsPayment Create(JsonObject request)
    {
        var payment = new NetsPayment(NewId(), request, DateTimeOffset.UtcNow);
        _payments[payment.Id] = payment;
        return payment;
    }

    public NetsPayment? Find(string paymentId) => _payments.GetValueOrDefault(paymentId);

    /// <summary>Every payment, the oldest first.</summary>
    public IReadOnlyList<NetsPayment> All() => [.. _payments.Values.OrderBy(payment => payment.Created)];

    /// <summary>A Nets payment or charge id: 32 lowercase hexadecimal characters.</summary>
    internal static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}

/// <summary>
/// One payment. The fake keeps the create request as the app sent it and answers from it, so a field the fake does
/// not model still reaches the inspection API. State changes take the payment's lock.
/// </summary>
public sealed class NetsPayment
{
    private readonly Lock _lock = new();
    private readonly List<NetsWebhookDelivery> _deliveries = [];

    internal NetsPayment(string id, JsonObject request, DateTimeOffset created)
    {
        Id = id;
        Request = request;
        Created = created;
    }

    public string Id { get; }

    /// <summary>The create request's body. Read it, never change it.</summary>
    public JsonObject Request { get; }

    public DateTimeOffset Created { get; }

    public NetsPaymentState State { get; private set; } = NetsPaymentState.Created;

    public DateTimeOffset? Charged { get; private set; }

    public string? ChargeId { get; private set; }

    public DateTimeOffset? Terminated { get; private set; }

    /// <summary><c>order.amount</c>, in the currency's lowest unit, such as øre.</summary>
    public long Amount => Order?["amount"] is JsonValue value && value.TryGetValue<long>(out var amount) ? amount : 0;

    public string? Currency => Text(Order?["currency"]);

    public string? Reference => Text(Order?["reference"]);

    public string? MyReference => Text(Request["myReference"]);

    public string? ReturnUrl => Text(Checkout?["returnUrl"]);

    public string? CancelUrl => Text(Checkout?["cancelUrl"]);

    public string? TermsUrl => Text(Checkout?["termsUrl"]);

    public JsonArray Items => Order?["items"] as JsonArray ?? [];

    public IReadOnlyList<NetsWebhookDelivery> Deliveries
    {
        get
        {
            lock (_lock)
            {
                return [.. _deliveries];
            }
        }
    }

    private JsonObject? Order => Request["order"] as JsonObject;

    private JsonObject? Checkout => Request["checkout"] as JsonObject;

    /// <summary>The payer paid. Possible until the app terminates the payment.</summary>
    public NetsTransition Pay() =>
        Move(NetsPaymentState.Paid, from => from is NetsPaymentState.Created or NetsPaymentState.Cancelled);

    /// <summary>The payer cancelled. Not once the payment is paid or terminated.</summary>
    public NetsTransition Cancel() => Move(NetsPaymentState.Cancelled, from => from is NetsPaymentState.Created);

    /// <summary>The app terminated the payment. Not once it is paid.</summary>
    public NetsTransition Terminate() =>
        Move(NetsPaymentState.Terminated, from => from is NetsPaymentState.Created or NetsPaymentState.Cancelled);

    /// <summary>The state and when it was charged and terminated, read together.</summary>
    public (NetsPaymentState State, DateTimeOffset? Charged, string? ChargeId, DateTimeOffset? Terminated) Snapshot()
    {
        lock (_lock)
        {
            return (State, Charged, ChargeId, Terminated);
        }
    }

    internal void AddDelivery(NetsWebhookDelivery delivery)
    {
        lock (_lock)
        {
            _deliveries.Add(delivery);
        }
    }

    private NetsTransition Move(NetsPaymentState to, Func<NetsPaymentState, bool> allowedFrom)
    {
        lock (_lock)
        {
            if (State == to)
            {
                return NetsTransition.Unchanged;
            }

            if (!allowedFrom(State))
            {
                return NetsTransition.Conflict;
            }

            State = to;
            if (to == NetsPaymentState.Paid)
            {
                Charged = DateTimeOffset.UtcNow;
                ChargeId = NetsPaymentStore.NewId();
            }
            else if (to == NetsPaymentState.Terminated)
            {
                Terminated = DateTimeOffset.UtcNow;
            }

            return NetsTransition.Changed;
        }
    }

    /// <summary>A time as Nets writes it: ISO 8601 in UTC.</summary>
    public static string Timestamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>An amount in the lowest unit as the hosted payment page shows it, such as <c>1,234.50 NOK</c>.</summary>
    public static string Money(long amount, string? currency) =>
        (amount / 100m).ToString("N2", CultureInfo.InvariantCulture)
        + (string.IsNullOrEmpty(currency) ? string.Empty : " " + currency);

    internal static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
