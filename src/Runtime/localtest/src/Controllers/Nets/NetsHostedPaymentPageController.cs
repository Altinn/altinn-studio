using System.Text.Json.Nodes;
using LocalTest.Models;
using LocalTest.Services.Nets;
using Microsoft.AspNetCore.Mvc;

namespace LocalTest.Controllers.Nets;

/// <summary>
/// The fake Nets Easy's hosted payment page, where the app sends the payer, and the list of payments for whoever
/// tests the app. The page shows the order and lets the payer pay or cancel. Paying charges the payment, sends the
/// webhooks the app registered, and sends the browser back to the app's <c>returnUrl</c>, as Nets does.
/// </summary>
public class NetsHostedPaymentPageController(NetsPaymentStore store, INetsWebhookSender webhooks) : Controller
{
    /// <summary>Where the page is on Localtest's public origin.</summary>
    public const string Path = "/nets/hostedpaymentpage";

    [HttpGet(Path)]
    public IActionResult Index([FromQuery] string pid, [FromQuery] string? language)
    {
        return store.Find(pid ?? string.Empty) is { } payment
            ? Page(payment, language, notice: null, StatusCodes.Status200OK)
            : UnknownPayment(pid);
    }

    [HttpPost(Path + "/{paymentId}/pay")]
    public IActionResult Pay(string paymentId, [FromForm] string? language)
    {
        if (store.Find(paymentId) is not { } payment)
        {
            return UnknownPayment(paymentId);
        }

        switch (payment.Pay())
        {
            case NetsTransition.Conflict:
                return Page(payment, language, "The service terminated this payment, so it cannot be paid.", 409);
            case NetsTransition.Changed:
                webhooks.Send(payment, NetsEvents.CheckoutCompleted, NetsEvents.ChargeCreated);
                break;
        }

        return Redirect(payment.ReturnUrl!);
    }

    [HttpPost(Path + "/{paymentId}/cancel")]
    public IActionResult Cancel(string paymentId, [FromForm] string? language)
    {
        if (store.Find(paymentId) is not { } payment)
        {
            return UnknownPayment(paymentId);
        }

        if (payment.CancelUrl is null)
        {
            return Page(payment, language, "The service sent no cancelUrl, so Nets shows no way to cancel.", 400);
        }

        return payment.Cancel() == NetsTransition.Conflict
            ? Page(payment, language, $"This payment is {payment.State.ToString().ToLowerInvariant()}.", 409)
            : Redirect(payment.CancelUrl);
    }

    /// <summary>The payments since Localtest started, with the webhooks sent for them. Webhook secrets are hidden.</summary>
    [HttpGet("/nets/payments")]
    public IActionResult Payments()
    {
        return Ok(new JsonArray([.. store.All().Select(payment => (JsonNode)PaymentView(payment))]));
    }

    internal static JsonObject PaymentView(NetsPayment payment)
    {
        var request = (JsonObject)payment.Request.DeepClone();
        if (request["notifications"]?["webHooks"] is JsonArray hooks)
        {
            foreach (var hook in hooks.OfType<JsonObject>().Where(hook => hook.ContainsKey("authorization")))
            {
                hook["authorization"] = "(hidden)";
            }
        }

        return new JsonObject
        {
            ["paymentId"] = payment.Id,
            ["state"] = payment.State.ToString().ToLowerInvariant(),
            ["created"] = NetsPayment.Timestamp(payment.Created),
            ["webhookDeliveries"] = new JsonArray([
                .. payment.Deliveries.Select(delivery =>
                    (JsonNode)
                        new JsonObject
                        {
                            ["at"] = NetsPayment.Timestamp(delivery.At),
                            ["event"] = delivery.EventName,
                            ["url"] = delivery.Url,
                            ["statusCode"] = delivery.StatusCode,
                            ["error"] = delivery.Error,
                        }
                ),
            ]),
            ["request"] = request,
        };
    }

    private ViewResult Page(NetsPayment payment, string? language, string? notice, int statusCode)
    {
        Response.StatusCode = statusCode;
        return View("HostedPaymentPage", new HostedPaymentPageModel(payment, language, notice));
    }

    private ContentResult UnknownPayment(string? paymentId) =>
        new()
        {
            StatusCode = StatusCodes.Status404NotFound,
            ContentType = "text/plain; charset=utf-8",
            Content =
                $"Localtest's Nets has no payment {paymentId}. Payments are kept in memory and lost when Localtest restarts, so start the payment again from the service.",
        };
}
