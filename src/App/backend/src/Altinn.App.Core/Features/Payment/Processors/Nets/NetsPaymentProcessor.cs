using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors.Nets.Models;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Features.Payment.Processors.Nets;

/// <summary>
/// Implementation of IPaymentProcessor for Nets. https://developer.nexigroup.com/nexi-checkout/en-EU/api/
/// </summary>
internal class NetsPaymentProcessor : IPaymentProcessor
{
    private readonly NetsPaymentSettings _settings;
    private readonly GeneralSettings _generalSettings;
    private readonly INetsClient _netsClient;
    private readonly INetsWebhookSecretProvider _webhookSecretProvider;
    private readonly IHostEnvironment _env;
    private readonly ILogger<NetsPaymentProcessor> _logger;

    /// <summary>
    /// Amounts are specified in the lowest monetary unit for the given currency, without punctuation marks. For example: 100,00 NOK is specified as 10000 and 9.99 USD is specified as 999.
    /// Entering the amount 100 corresponds to 1 unit of the currency entered, such as e.g. 1 NOK.
    /// </summary>
    private const int LowestMonetaryUnitMultiplier = 100;

    /// <summary>
    /// Implementation of IPaymentProcessor for Nets.
    /// </summary>
    public NetsPaymentProcessor(
        INetsClient netsClient,
        IOptions<NetsPaymentSettings> settings,
        IOptions<GeneralSettings> generalSettings,
        INetsWebhookSecretProvider webhookSecretProvider,
        IHostEnvironment env,
        ILogger<NetsPaymentProcessor> logger
    )
    {
        _netsClient = netsClient;
        _settings = settings.Value;
        _generalSettings = generalSettings.Value;
        _webhookSecretProvider = webhookSecretProvider;
        _env = env;
        _logger = logger;
    }

    /// <inheritdoc />
    public string PaymentProcessorId => "Nets Easy";

    /// <inheritdoc />
    public async Task<PaymentDetails> StartPayment(
        Instance instance,
        OrderDetails orderDetails,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        var instanceIdentifier = new InstanceIdentifier(instance);
        string baseUrl = _generalSettings.FormattedExternalAppBaseUrl(new AppIdentifier(instance));
        var altinnAppUrl = $"{baseUrl}instance/{instanceIdentifier}";

        if (_settings.MerchantHandlesConsumerData == true && orderDetails.Payer is null)
        {
            throw new PaymentException(
                "Payer is missing in orderDetails. MerchantHandlesConsumerData is set to true. Payer must be provided."
            );
        }
        var payment = new NetsCreatePayment()
        {
            Order = new NetsOrder
            {
                Amount = (int)(orderDetails.TotalPriceIncVat * LowestMonetaryUnitMultiplier),
                Currency = orderDetails.Currency,
                Reference = orderDetails.OrderReference,
                Items = orderDetails
                    .OrderLines.Select(l => new NetsOrderItem()
                    {
                        Reference = l.Id,
                        Name = l.Name,
                        Quantity = l.Quantity,
                        Unit = l.Unit,
                        UnitPrice = (int)(l.PriceExVat * LowestMonetaryUnitMultiplier),
                        GrossTotalAmount = (int)(
                            l.PriceExVat * LowestMonetaryUnitMultiplier * l.Quantity * (1 + l.VatPercent / 100)
                        ),
                        NetTotalAmount = (int)(l.PriceExVat * LowestMonetaryUnitMultiplier * l.Quantity),
                        TaxAmount = (int)(
                            l.PriceExVat * LowestMonetaryUnitMultiplier * l.Quantity * (l.VatPercent / 100)
                        ),
                        TaxRate = (int)(l.VatPercent * LowestMonetaryUnitMultiplier),
                    })
                    .ToList(),
            },
            MyReference = instance.Id.Split('/')[1],
            PaymentMethodsConfiguration = _settings
                .PaymentMethodsConfiguration?.Select(x => new NetsPaymentMethodConfiguration
                {
                    Name = x.Name,
                    Enabled = x.Enabled,
                })
                .ToList(),
            Checkout = new NetsCheckout
            {
                IntegrationType = "HostedPaymentPage",
                TermsUrl = _settings.TermsUrl,
                ReturnUrl = altinnAppUrl,
                CancelUrl = altinnAppUrl,
                Consumer = NetsMapper.MapConsumerDetails(orderDetails.Payer),
                MerchantHandlesConsumerData = _settings.MerchantHandlesConsumerData ?? orderDetails.Payer is not null,
                ConsumerType = new NetsConsumerType
                {
                    SupportedTypes = NetsMapper.MapConsumerTypes(orderDetails.AllowedPayerTypes),
                },
                Appearance = new NetsAppearance
                {
                    DisplayOptions = new NetsAppearance.NetsDisplayOptions
                    {
                        ShowOrderSummary = _settings.ShowOrderSummary,
                        ShowMerchantName = _settings.ShowMerchantName,
                    },
                },
                Charge = true,
            },
        };

        // Nets calls the app back when the payment is completed, signed with an AppCodes:PaymentsCallback code. The
        // platform provisions the codes, and studioctl does for a local run against localtest's Nets fake. Development
        // only tolerates a missing code, as in a local run without one, where nothing could call back anyway: the
        // payment then starts without a webhook. Elsewhere a missing code stops the payment, as it always has.
        if (!_env.IsDevelopment() || _webhookSecretProvider.HasSigningCode())
        {
            string webhookSecret = _webhookSecretProvider.GetSigningSecret();
            payment.Notifications = new NetsNotifications()
            {
                WebHooks =
                [
                    new NetsWebHook()
                    {
                        Authorization = webhookSecret,
                        Url = $"{baseUrl}instances/{instance.Id}/payment/nets-webhook-listener",
                        EventName = "payment.checkout.completed",
                    },
                ],
            };
        }
        else
        {
            _logger.LogInformation(
                "Starting Nets payment for instance {altinn.instance.guid} without a webhook, since AppCodes:PaymentsCallback has no unexpired code.",
                instanceIdentifier.InstanceGuid
            );
        }

        HttpApiResult<NetsCreatePaymentSuccess> httpApiResult = await _netsClient.CreatePayment(
            payment,
            cancellationToken
        );
        if (!httpApiResult.IsSuccess || httpApiResult.Result?.HostedPaymentPageUrl is null)
        {
            throw new PaymentException($"Failed to create payment. Status code: {(int)httpApiResult.Status}");
        }

        string hostedPaymentPageUrl = httpApiResult.Result.HostedPaymentPageUrl;
        string paymentId = httpApiResult.Result.PaymentId;

        return new PaymentDetails
        {
            PaymentId = paymentId,
            RedirectUrl = AddLanguageQueryParam(hostedPaymentPageUrl, language),
        };
    }

    /// <inheritdoc />
    public async Task<bool> TerminatePayment(
        Instance instance,
        PaymentInformation paymentInformation,
        CancellationToken cancellationToken = default
    )
    {
        if (paymentInformation.PaymentDetails?.PaymentId is null)
        {
            throw new PaymentException("PaymentId is missing in paymentInformation. Can't terminate.");
        }

        bool result = await _netsClient.TerminatePayment(
            paymentInformation.PaymentDetails.PaymentId,
            cancellationToken
        );
        return result;
    }

    /// <inheritdoc />
    public async Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(
        Instance instance,
        string paymentId,
        decimal expectedTotalIncVat,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        HttpApiResult<NetsPaymentFull> httpApiResult = await _netsClient.RetrievePayment(paymentId, cancellationToken);

        if (!httpApiResult.IsSuccess || httpApiResult.Result is null)
        {
            throw new PaymentException($"Failed to retrieve payment. Status code: {(int)httpApiResult.Status}");
        }

        NetsPayment payment =
            httpApiResult.Result.Payment
            ?? throw new PaymentException("Payment information is null in the response from Nets");
        decimal? chargedAmount = payment.Summary?.ChargedAmount;

        PaymentStatus status = chargedAmount > 0 ? PaymentStatus.Paid : PaymentStatus.Created;
        NetsPaymentDetails? paymentPaymentDetails = payment.PaymentDetails;

        NetsCheckoutUrls checkout =
            payment.Checkout ?? throw new PaymentException("Checkout information is missing in the response from Nets");
        string checkoutUrl =
            checkout.Url ?? throw new PaymentException("Checkout URL is missing in the response from Nets");

        PaymentDetails paymentDetails = new()
        {
            PaymentId = paymentId,
            RedirectUrl = AddLanguageQueryParam(checkoutUrl, language),
            Payer = NetsMapper.MapPayerDetails(payment.Consumer),
            PaymentType = paymentPaymentDetails?.PaymentType,
            PaymentMethod = paymentPaymentDetails?.PaymentMethod,
            CreatedDate = payment.Created,
            ChargedDate = payment.Charges?.FirstOrDefault()?.Created,
            InvoiceDetails = NetsMapper.MapInvoiceDetails(paymentPaymentDetails?.InvoiceDetails),
            CardDetails = NetsMapper.MapCardDetails(paymentPaymentDetails?.CardDetails),
        };

        return (status, paymentDetails);
    }

    private static string AddLanguageQueryParam(string url, string? language)
    {
        string? languageCode = language switch
        {
            "nb" => "nb-NO",
            "nn" => "nb-NO", //No support for Nynorsk. Using Bokmål.
            _ => null,
        };

        if (string.IsNullOrEmpty(languageCode))
            return url;

        return QueryHelpers.AddQueryString(url, "language", languageCode);
    }
}
