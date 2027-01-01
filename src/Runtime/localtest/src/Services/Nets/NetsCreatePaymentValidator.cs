using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalTest.Services.Nets;

/// <summary>
/// Repeats the checks Nets makes on a create payment request that an app's request depends on: an order whose amount
/// is the sum of its items, a currency, and a hosted payment page with the terms and return addresses. Like the other
/// emulations, it must never refuse a request Nets accepts, so where in doubt it is more lenient than Nets.
/// </summary>
public static class NetsCreatePaymentValidator
{
    /// <summary>The errors by field, in Nets' format, or none for a valid request.</summary>
    public static Dictionary<string, List<string>> Validate(JsonObject body)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string field, string message)
        {
            if (!errors.TryGetValue(field, out var messages))
            {
                errors[field] = messages = [];
            }

            messages.Add(message);
        }

        if (body["order"] is not JsonObject order)
        {
            Add("order", "The order is required.");
        }
        else
        {
            var amount = Integer(order["amount"]);
            if (amount is not > 0)
            {
                Add("order.amount", "The amount must be a positive integer in the currency's lowest unit.");
            }

            if (NetsPayment.Text(order["currency"]) is not { Length: 3 })
            {
                Add("order.currency", "The currency must be a three-letter ISO 4217 code.");
            }

            if (order["items"] is not JsonArray { Count: > 0 } items)
            {
                Add("order.items", "At least one order item is required.");
            }
            else
            {
                long sum = 0;
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i] is not JsonObject item)
                    {
                        Add($"order.items[{i}]", "An order item must be an object.");
                        continue;
                    }

                    foreach (var field in new[] { "reference", "name", "unit" })
                    {
                        if (string.IsNullOrEmpty(NetsPayment.Text(item[field])))
                        {
                            Add($"order.items[{i}].{field}", $"The {field} is required.");
                        }
                    }

                    foreach (var field in new[] { "unitPrice", "grossTotalAmount", "netTotalAmount" })
                    {
                        if (Integer(item[field]) is null)
                        {
                            Add($"order.items[{i}].{field}", $"The {field} must be an integer.");
                        }
                    }

                    sum += Integer(item["grossTotalAmount"]) ?? 0;
                }

                if (amount is > 0 && sum != amount)
                {
                    Add(
                        "order.amount",
                        $"The amount ({amount}) must match the sum of the order items' grossTotalAmount ({sum})."
                    );
                }
            }
        }

        if (body["checkout"] is not JsonObject checkout)
        {
            Add("checkout", "The checkout is required.");
            return errors;
        }

        if (NetsPayment.Text(checkout["integrationType"]) != "HostedPaymentPage")
        {
            Add(
                "checkout.integrationType",
                "Localtest's Nets serves the hosted payment page only, so integrationType must be HostedPaymentPage."
            );
        }

        if (!IsHttpUrl(NetsPayment.Text(checkout["termsUrl"])))
        {
            Add("checkout.termsUrl", "The termsUrl is required, as an absolute http(s) URL.");
        }

        if (!IsHttpUrl(NetsPayment.Text(checkout["returnUrl"])))
        {
            Add(
                "checkout.returnUrl",
                "The returnUrl is required for the hosted payment page, as an absolute http(s) URL."
            );
        }

        if (checkout["cancelUrl"] is { } cancelUrl && !IsHttpUrl(NetsPayment.Text(cancelUrl)))
        {
            Add("checkout.cancelUrl", "The cancelUrl must be an absolute http(s) URL.");
        }

        if (body["notifications"]?["webHooks"] is JsonArray hooks)
        {
            for (var i = 0; i < hooks.Count; i++)
            {
                if (!IsHttpUrl(NetsPayment.Text(hooks[i]?["url"])))
                {
                    Add($"notifications.webHooks[{i}].url", "The url must be an absolute http(s) URL.");
                }

                if (string.IsNullOrEmpty(NetsPayment.Text(hooks[i]?["eventName"])))
                {
                    Add($"notifications.webHooks[{i}].eventName", "The eventName is required.");
                }
            }
        }

        return errors;
    }

    private static long? Integer(JsonNode? node) =>
        node is JsonValue value
        && value.GetValueKind() == JsonValueKind.Number
        && value.TryGetValue<long>(out var number)
            ? number
            : null;

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
