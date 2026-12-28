using System.Globalization;
using System.Text.Json.Nodes;
using LocalTest.Services.Nets;

namespace LocalTest.Models;

/// <summary>The fake Nets Easy's hosted payment page for one payment.</summary>
public sealed record HostedPaymentPageModel(NetsPayment Payment, string? Language, string? Notice)
{
    /// <summary>The state, read once, so the page shows one state throughout.</summary>
    public NetsPaymentState State { get; } = Payment.State;

    public string StateName => State.ToString().ToLowerInvariant();

    /// <summary>The order lines as the page lists them, with amounts in the currency's main unit.</summary>
    public IEnumerable<(string Name, string Quantity, string UnitPrice, string Vat, string Total)> Lines =>
        Payment
            .Items.OfType<JsonObject>()
            .Select(item =>
                (
                    NetsPayment.Text(item["name"]) ?? string.Empty,
                    $"{item["quantity"]?.ToJsonString()} {NetsPayment.Text(item["unit"])}".Trim(),
                    NetsPayment.Money(Number(item["unitPrice"]), null),
                    (Number(item["taxRate"]) / 100m).ToString("0.##", CultureInfo.InvariantCulture) + " %",
                    NetsPayment.Money(Number(item["grossTotalAmount"]), null)
                )
            );

    public string Total => NetsPayment.Money(Payment.Amount, Payment.Currency);

    private static long Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;
}
