using System.Text.Json;
using System.Text.Json.Nodes;
using LocalTest.Configuration;
using LocalTest.Services.Nets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LocalTest.Controllers.Nets;

/// <summary>
/// Emulates the part of the Nets Easy (Nexi Checkout) Payment API v1 that app-lib's Nets payment processor calls:
/// create, retrieve and terminate a payment. studioctl points the app's <c>NetsPaymentSettings:BaseUrl</c> at
/// Localtest's root, since app-lib's client posts and gets with absolute paths (<c>/v1/payments</c>) that drop the
/// base URL's path. Nets refuses a request without its secret key, so the fake refuses one without an
/// <c>Authorization</c> header, but it accepts any key. The payer pays or cancels on
/// <see cref="NetsHostedPaymentPageController"/>.
/// </summary>
[ApiController]
[Route("v1/payments")]
public class NetsPaymentsController(
    NetsPaymentStore store,
    INetsWebhookSender webhooks,
    IOptions<GeneralSettings> generalSettings
) : ControllerBase
{
    /// <summary>Creates a payment, and answers the address of the hosted payment page the app sends the payer to.</summary>
    [HttpPost]
    public IActionResult Create([FromBody] JsonElement body)
    {
        if (MissingKey() is { } unauthorized)
        {
            return unauthorized;
        }

        if (JsonNode.Parse(body.GetRawText()) is not JsonObject request)
        {
            return Errors(new() { ["body"] = ["The body must be a JSON object."] });
        }

        var errors = NetsCreatePaymentValidator.Validate(request);
        if (errors.Count > 0)
        {
            return Errors(errors);
        }

        var payment = store.Create(request);
        webhooks.Send(payment, NetsEvents.PaymentCreated);
        return StatusCode(
            StatusCodes.Status201Created,
            new JsonObject { ["paymentId"] = payment.Id, ["hostedPaymentPageUrl"] = HostedPaymentPageUrl(payment) }
        );
    }

    /// <summary>
    /// Answers a payment with the fields app-lib reads: a charged amount above 0 means paid, and <c>checkout.url</c>
    /// is required.
    /// </summary>
    [HttpGet("{paymentId}")]
    public IActionResult Retrieve(string paymentId)
    {
        if (MissingKey() is { } unauthorized)
        {
            return unauthorized;
        }

        return store.Find(paymentId) is { } payment
            ? Ok(new JsonObject { ["payment"] = PaymentJson(payment, HostedPaymentPageUrl(payment)) })
            : PaymentNotFound(paymentId);
    }

    /// <summary>Terminates a payment the payer has not paid, as the app does when the payer goes back from the payment task.</summary>
    [HttpPut("{paymentId}/terminate")]
    public IActionResult Terminate(string paymentId)
    {
        if (MissingKey() is { } unauthorized)
        {
            return unauthorized;
        }

        if (store.Find(paymentId) is not { } payment)
        {
            return PaymentNotFound(paymentId);
        }

        return payment.Terminate() == NetsTransition.Conflict
            ? Errors(new() { ["paymentId"] = [$"Payment {payment.Id} is charged and cannot be terminated."] })
            : NoContent();
    }

    /// <summary>The address the browser opens the hosted payment page at, on Localtest's public origin.</summary>
    private string HostedPaymentPageUrl(NetsPayment payment) =>
        generalSettings.Value.BaseUrl.TrimEnd('/') + NetsHostedPaymentPageController.Path + "?pid=" + payment.Id;

    /// <summary>A payment as Nets' <c>GET v1/payments/{paymentId}</c> answers it, in Nets' field names.</summary>
    internal static JsonObject PaymentJson(NetsPayment payment, string hostedPaymentPageUrl)
    {
        var (state, charged, chargeId, terminated) = payment.Snapshot();
        var paid = state == NetsPaymentState.Paid;
        var summary = new JsonObject();
        var paymentDetails = new JsonObject
        {
            ["invoiceDetails"] = new JsonObject(),
            ["cardDetails"] = new JsonObject(),
        };
        if (paid)
        {
            summary["reservedAmount"] = payment.Amount;
            summary["chargedAmount"] = payment.Amount;
            // Nets' Visa test card.
            paymentDetails["paymentType"] = "CARD";
            paymentDetails["paymentMethod"] = "Visa";
            paymentDetails["cardDetails"] = new JsonObject
            {
                ["maskedPan"] = "492500******0004",
                ["expiryDate"] = "1230",
            };
        }

        var json = new JsonObject
        {
            ["paymentId"] = payment.Id,
            ["summary"] = summary,
            ["consumer"] = Consumer(payment.Request["checkout"]?["consumer"] as JsonObject),
            ["paymentDetails"] = paymentDetails,
            ["orderDetails"] = new JsonObject
            {
                ["amount"] = payment.Amount,
                ["currency"] = payment.Currency,
                ["reference"] = payment.Reference,
            },
            ["checkout"] = new JsonObject { ["url"] = hostedPaymentPageUrl, ["cancelUrl"] = payment.CancelUrl },
            ["created"] = NetsPayment.Timestamp(payment.Created),
            ["myReference"] = payment.MyReference,
        };
        if (paid)
        {
            json["charges"] = new JsonArray(
                new JsonObject
                {
                    ["chargeId"] = chargeId,
                    ["amount"] = payment.Amount,
                    ["created"] = NetsPayment.Timestamp(charged!.Value),
                    ["orderItems"] = payment.Items.DeepClone(),
                }
            );
        }

        if (terminated is { } at)
        {
            json["terminated"] = NetsPayment.Timestamp(at);
        }

        return json;
    }

    /// <summary>
    /// The consumer as Nets answers it, from the consumer the app sent: a company's <c>contact</c> becomes its
    /// <c>contactDetails</c>, and the email and phone number go to the person or the company's contact. Without one,
    /// the consumer is empty, as the payer would type it on Nets' page.
    /// </summary>
    private static JsonObject Consumer(JsonObject? sent)
    {
        var consumer = new JsonObject();
        if (sent is null)
        {
            return consumer;
        }

        foreach (var address in new[] { "shippingAddress", "billingAddress" })
        {
            if (sent[address] is JsonObject value)
            {
                consumer[address] = value.DeepClone();
            }
        }

        if (sent["company"] is JsonObject company)
        {
            var contact = company["contact"] as JsonObject;
            consumer["company"] = new JsonObject
            {
                ["name"] = company["name"]?.DeepClone(),
                ["registrationNumber"] = company["registrationNumber"]?.DeepClone(),
                ["contactDetails"] = new JsonObject
                {
                    ["firstName"] = contact?["firstName"]?.DeepClone(),
                    ["lastName"] = contact?["lastName"]?.DeepClone(),
                    ["email"] = sent["email"]?.DeepClone(),
                    ["phoneNumber"] = sent["phoneNumber"]?.DeepClone(),
                },
            };
        }

        if (sent["privatePerson"] is JsonObject person)
        {
            consumer["privatePerson"] = new JsonObject
            {
                ["firstName"] = person["firstName"]?.DeepClone(),
                ["lastName"] = person["lastName"]?.DeepClone(),
                ["email"] = sent["email"]?.DeepClone(),
                ["phoneNumber"] = sent["phoneNumber"]?.DeepClone(),
            };
        }

        return consumer;
    }

    private IActionResult? MissingKey() =>
        string.IsNullOrWhiteSpace(Request.Headers.Authorization.ToString())
            ? StatusCode(
                StatusCodes.Status401Unauthorized,
                new JsonObject { ["message"] = "Unauthorized: the Authorization header must be the secret API key." }
            )
            : null;

    private NotFoundObjectResult PaymentNotFound(string paymentId) =>
        NotFound(
            new JsonObject
            {
                ["message"] = $"No payment {paymentId}.",
                ["code"] = "404",
                ["source"] = "localtest",
            }
        );

    /// <summary>Nets' 400: <c>{"errors": {"field": ["message"]}}</c>.</summary>
    private BadRequestObjectResult Errors(Dictionary<string, List<string>> errors)
    {
        var json = new JsonObject();
        foreach (var (field, messages) in errors)
        {
            json[field] = new JsonArray([.. messages.Select(message => (JsonNode)message)]);
        }

        return BadRequest(new JsonObject { ["errors"] = json });
    }
}
