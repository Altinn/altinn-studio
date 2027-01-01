using System.Text.Json;
using System.Text.Json.Nodes;
using LocalTest.Configuration;
using LocalTest.Controllers.Nets;
using LocalTest.Models;
using LocalTest.Services.Nets;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalTest.Tests.Nets;

public class NetsPaymentsControllerTests
{
    private const string BaseUrl = "http://local.altinn.cloud:8000";
    private const string ReturnUrl = "http://local.altinn.cloud:8000/ttd/payment-test/#/instance/501337/guid";

    private readonly NetsPaymentStore _store = new();
    private readonly RecordingWebhookSender _webhooks = new();

    [Fact]
    public void CreateRetrievePay_IsWhatAppLibReadsAsPaid()
    {
        var created = Json(Api().Create(Body(CreateRequest())), StatusCodes.Status201Created);
        var paymentId = created["paymentId"]!.GetValue<string>();
        Assert.Equal(
            $"{BaseUrl}/nets/hostedpaymentpage?pid={paymentId}",
            created["hostedPaymentPageUrl"]!.GetValue<string>()
        );
        Assert.Equal([NetsEvents.PaymentCreated], _webhooks.Sent.Single().Events);

        var before = Json(Api().Retrieve(paymentId))["payment"]!;
        Assert.Null(before["summary"]!["chargedAmount"]);
        Assert.Equal(
            $"{BaseUrl}/nets/hostedpaymentpage?pid={paymentId}",
            before["checkout"]!["url"]!.GetValue<string>()
        );

        var redirect = Assert.IsType<RedirectResult>(Page().Pay(paymentId, language: null));
        Assert.Equal(ReturnUrl, redirect.Url);
        Assert.Equal([NetsEvents.CheckoutCompleted, NetsEvents.ChargeCreated], _webhooks.Sent.Last().Events);

        var after = Json(Api().Retrieve(paymentId))["payment"]!;
        Assert.Equal(25000, after["summary"]!["chargedAmount"]!.GetValue<long>());
        Assert.NotNull(after["charges"]![0]!["created"]);
        Assert.Equal("Visa", after["paymentDetails"]!["paymentMethod"]!.GetValue<string>());
    }

    [Fact]
    public void Pay_Twice_SendsTheWebhooksOnce()
    {
        var paymentId = CreatePayment();

        Page().Pay(paymentId, language: null);
        Page().Pay(paymentId, language: null);

        Assert.Single(_webhooks.Sent, sent => sent.Events.Contains(NetsEvents.CheckoutCompleted));
    }

    [Fact]
    public void Cancel_GoesBackToCancelUrl_AndThePayerMayStillPay()
    {
        var paymentId = CreatePayment();

        var cancelled = Assert.IsType<RedirectResult>(Page().Cancel(paymentId, language: null));
        Assert.Equal("http://local.altinn.cloud:8000/ttd/payment-test/cancel", cancelled.Url);
        Assert.Equal(NetsPaymentState.Cancelled, _store.Find(paymentId)!.State);

        Assert.IsType<RedirectResult>(Page().Pay(paymentId, language: null));
        Assert.Equal(NetsPaymentState.Paid, _store.Find(paymentId)!.State);
    }

    [Fact]
    public void Terminate_AnUnpaidPayment_EndsIt_AndThePageCannotPayIt()
    {
        var paymentId = CreatePayment();

        Assert.IsType<NoContentResult>(Api().Terminate(paymentId));
        var terminated = Json(Api().Retrieve(paymentId))["payment"]!;
        Assert.NotNull(terminated["terminated"]);

        var controller = Page();
        var page = Assert.IsType<ViewResult>(controller.Pay(paymentId, language: null));
        Assert.Equal(StatusCodes.Status409Conflict, controller.Response.StatusCode);
        Assert.Equal(NetsPaymentState.Terminated, Assert.IsType<HostedPaymentPageModel>(page.Model).State);
        Assert.DoesNotContain(_webhooks.Sent, sent => sent.Events.Contains(NetsEvents.CheckoutCompleted));
    }

    [Fact]
    public void Terminate_APaidPayment_IsRefused()
    {
        var paymentId = CreatePayment();
        Page().Pay(paymentId, language: null);

        var refused = Json(Api().Terminate(paymentId), StatusCodes.Status400BadRequest);

        Assert.NotNull(refused["errors"]!["paymentId"]);
        Assert.Equal(NetsPaymentState.Paid, _store.Find(paymentId)!.State);
    }

    [Fact]
    public void EveryApiCall_WithoutTheSecretKey_Is401()
    {
        var paymentId = CreatePayment();

        Assert.Equal(StatusCodes.Status401Unauthorized, Status(Api(key: null).Create(Body(CreateRequest()))));
        Assert.Equal(StatusCodes.Status401Unauthorized, Status(Api(key: null).Retrieve(paymentId)));
        Assert.Equal(StatusCodes.Status401Unauthorized, Status(Api(key: null).Terminate(paymentId)));
    }

    [Fact]
    public void AnUnknownPayment_Is404()
    {
        Assert.IsType<NotFoundObjectResult>(Api().Retrieve("0123456789abcdef0123456789abcdef"));
        Assert.IsType<NotFoundObjectResult>(Api().Terminate("0123456789abcdef0123456789abcdef"));
        Assert.Equal(
            StatusCodes.Status404NotFound,
            Assert.IsType<ContentResult>(Page().Index("0123456789abcdef0123456789abcdef", null)).StatusCode
        );
    }

    [Fact]
    public void Create_WithAnAmountThatIsNotTheSumOfTheItems_IsRefusedAsNetsDoes()
    {
        var request = CreateRequest();
        request["order"]!["amount"] = 100;

        var refused = Json(Api().Create(Body(request)), StatusCodes.Status400BadRequest);

        Assert.Contains("must match the sum", refused["errors"]!["order.amount"]![0]!.GetValue<string>());
        Assert.Empty(_store.All());
    }

    [Fact]
    public void Create_WithoutReturnUrlOrTermsUrl_IsRefused()
    {
        var request = CreateRequest();
        request["checkout"]!.AsObject().Remove("returnUrl");
        request["checkout"]!.AsObject().Remove("termsUrl");

        var errors = Json(Api().Create(Body(request)), StatusCodes.Status400BadRequest)["errors"]!.AsObject();

        Assert.True(errors.ContainsKey("checkout.returnUrl"));
        Assert.True(errors.ContainsKey("checkout.termsUrl"));
    }

    [Fact]
    public void Payments_HidesTheWebhookSecret()
    {
        CreatePayment();

        var payments = Assert.IsType<JsonArray>(Assert.IsType<OkObjectResult>(Page().Payments()).Value);

        var hook = payments.Single()!["request"]!["notifications"]!["webHooks"]![0]!;
        Assert.Equal("(hidden)", hook["authorization"]!.GetValue<string>());
        Assert.Contains("webhook-secret", _store.All().Single().Request.ToJsonString());
    }

    [Fact]
    public void Index_ShowsTheOrder()
    {
        var paymentId = CreatePayment();

        var page = Assert.IsType<ViewResult>(Page().Index(paymentId, "nb-NO"));

        var model = Assert.IsType<HostedPaymentPageModel>(page.Model);
        Assert.Equal("250.00 NOK", model.Total);
        Assert.Equal(("Fee", "1 pcs", "200.00", "25 %", "250.00"), model.Lines.Single());
    }

    /// <summary>A create request as app-lib's Nets processor sends it, with its webhook.</summary>
    internal static JsonObject CreateRequest() =>
        JsonNode
            .Parse(
                $$"""
                {
                  "order": {
                    "items": [
                      { "reference": "1", "name": "Fee", "quantity": 1, "unit": "pcs", "unitPrice": 20000,
                        "taxRate": 2500, "taxAmount": 5000, "grossTotalAmount": 25000, "netTotalAmount": 20000 }
                    ],
                    "amount": 25000,
                    "currency": "NOK",
                    "reference": "order-1"
                  },
                  "checkout": {
                    "integrationType": "HostedPaymentPage",
                    "termsUrl": "https://www.altinn.no/",
                    "returnUrl": "{{ReturnUrl}}",
                    "cancelUrl": "http://local.altinn.cloud:8000/ttd/payment-test/cancel",
                    "charge": true
                  },
                  "myReference": "guid",
                  "notifications": {
                    "webHooks": [
                      { "eventName": "payment.checkout.completed",
                        "url": "http://local.altinn.cloud:8000/ttd/payment-test/instances/501337/guid/payment/nets-webhook-listener",
                        "authorization": "webhook-secret" }
                    ]
                  }
                }
                """
            )!
            .AsObject();

    private string CreatePayment() =>
        Json(Api().Create(Body(CreateRequest())), StatusCodes.Status201Created)["paymentId"]!.GetValue<string>();

    private NetsPaymentsController Api(string? key = "test-secret-key")
    {
        var context = new DefaultHttpContext();
        if (key is not null)
        {
            context.Request.Headers.Authorization = key;
        }

        return new NetsPaymentsController(
            _store,
            _webhooks,
            Options.Create(new GeneralSettings { BaseUrl = BaseUrl + "/" })
        )
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };
    }

    private NetsHostedPaymentPageController Page() =>
        new(_store, _webhooks) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

    private static JsonElement Body(JsonObject request) => JsonDocument.Parse(request.ToJsonString()).RootElement;

    private static int? Status(IActionResult result) =>
        Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode;

    private static JsonNode Json(IActionResult result, int status = StatusCodes.Status200OK)
    {
        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(status, objectResult.StatusCode ?? StatusCodes.Status200OK);
        return Assert.IsAssignableFrom<JsonNode>(objectResult.Value);
    }

    private sealed class RecordingWebhookSender : INetsWebhookSender
    {
        public List<(NetsPayment Payment, string[] Events)> Sent { get; } = [];

        public void Send(NetsPayment payment, params string[] events) => Sent.Add((payment, events));
    }
}
