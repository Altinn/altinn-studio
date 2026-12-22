using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Features.Payment.Services;

/// <summary>
/// Service that wraps most payment related features
/// </summary>
internal class PaymentService : IPaymentService
{
    private readonly IDataService _dataService;
    private readonly ILogger<PaymentService> _logger;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly GeneralSettings _generalSettings;
    private readonly AppIdentifier _app;
    private readonly IAuthenticationTokenResolver _authenticationTokenResolver;
    private readonly Telemetry? _telemetry;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaymentService"/> class.
    /// </summary>
    public PaymentService(
        IDataService dataService,
        ILogger<PaymentService> logger,
        AppImplementationFactory appImplementationFactory,
        IHttpClientFactory httpClientFactory,
        IOptions<GeneralSettings> generalSettings,
        AppIdentifier app,
        IAuthenticationTokenResolver authenticationTokenResolver,
        Telemetry? telemetry = null
    )
    {
        _dataService = dataService;
        _logger = logger;
        _appImplementationFactory = appImplementationFactory;
        _httpClientFactory = httpClientFactory;
        _generalSettings = generalSettings.Value;
        _app = app;
        _authenticationTokenResolver = authenticationTokenResolver;
        _telemetry = telemetry;
    }

    /// <inheritdoc/>
    public async Task<(PaymentInformation paymentInformation, bool alreadyPaid)> StartPayment(
        Instance instance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = _telemetry?.StartPaymentServiceActivity();
        var (instanceOwnerPartyId, instanceGuid) = InstanceLogIds.Of(instance);
        try
        {
            _logger.LogInformation(
                "Starting payment for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
                instanceOwnerPartyId,
                instanceGuid
            );

            var orderDetailsCalculator = _appImplementationFactory.Get<IOrderDetailsCalculator>();
            if (orderDetailsCalculator == null)
            {
                throw new PaymentException(
                    "You must add an implementation of the IOrderDetailsCalculator interface to the DI container. See payment related documentation."
                );
            }

            string dataTypeId = paymentConfiguration.PaymentDataType;

            (Guid dataElementId, PaymentInformation? existingPaymentInformation) =
                await _dataService.GetByType<PaymentInformation>(
                    instance,
                    dataTypeId,
                    cancellationToken: cancellationToken
                );

            if (existingPaymentInformation?.PaymentDetails != null)
            {
                if (existingPaymentInformation.Status == PaymentStatus.Paid)
                {
                    _logger.LogWarning(
                        "Payment with payment id {altinn.payment.id} already paid for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}. Cannot start new payment",
                        existingPaymentInformation.PaymentDetails.PaymentId,
                        instanceOwnerPartyId,
                        instanceGuid
                    );

                    return (existingPaymentInformation, true);
                }

                _logger.LogWarning(
                    "Payment with payment id {altinn.payment.id} already started for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}. Trying to cancel before creating new payment",
                    existingPaymentInformation.PaymentDetails.PaymentId,
                    instanceOwnerPartyId,
                    instanceGuid
                );

                await CancelAndDelete(instance, dataElementId, existingPaymentInformation, cancellationToken);
            }

            OrderDetails orderDetails;
            using (var orderDetailsActivity = _telemetry?.StartCalculateOrderDetailsActivity(orderDetailsCalculator))
            {
                try
                {
                    orderDetails = await orderDetailsCalculator.CalculateOrderDetails(
                        instance,
                        language,
                        cancellationToken
                    );
                }
                catch (Exception ex)
                {
                    orderDetailsActivity?.Errored(ex);
                    throw;
                }
            }
            var paymentProcessors = _appImplementationFactory.GetAll<IPaymentProcessor>();
            IPaymentProcessor paymentProcessor =
                paymentProcessors.FirstOrDefault(p => p.PaymentProcessorId == orderDetails.PaymentProcessorId)
                ?? throw new PaymentException(
                    $"Payment processor with ID '{orderDetails.PaymentProcessorId}' not found for instance {instance.Id}."
                );

            //If the sum of the order is 0, we can skip invoking the payment processor.
            PaymentDetails? startedPayment =
                orderDetails.TotalPriceIncVat > 0
                    ? await paymentProcessor.StartPayment(instance, orderDetails, language, cancellationToken)
                    : null;

            _logger.LogInformation(
                startedPayment != null
                    ? "Payment started successfully using {altinn.payment.processor.id} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}"
                    : "Skipping starting payment using {altinn.payment.processor.id} since order sum is zero for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
                paymentProcessor.PaymentProcessorId,
                instanceOwnerPartyId,
                instanceGuid
            );

            PaymentInformation paymentInformation = new()
            {
                TaskId = instance.Process.CurrentTask.ElementId,
                Status = startedPayment != null ? PaymentStatus.Created : PaymentStatus.Skipped,
                OrderDetails = orderDetails,
                PaymentDetails = startedPayment,
            };

            // The payment now exists at the processor, so storing its reference must not be cut short by the
            // request ending: without the stored payment ID nothing could ever terminate or verify it.
            await _dataService.InsertJsonObject(
                new InstanceIdentifier(instance),
                dataTypeId,
                paymentInformation,
                cancellationToken: CancellationToken.None
            );
            return (paymentInformation, false);
        }
        catch (Exception ex)
        {
            activity?.Errored(ex);
            throw;
        }
    }

    /// <inheritdoc/>
    public Task<PaymentInformation> CheckAndStorePaymentStatus(
        Instance instance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        string taskId =
            instance.Process?.CurrentTask?.ElementId ?? throw new PaymentException("Instance has no current task.");
        return CheckPaymentStatusInternal(
            instance,
            paymentConfiguration,
            taskId,
            language,
            persistUpdates: true,
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public Task<PaymentInformation> CheckPaymentStatus(
        Instance instance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string taskId,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        return CheckPaymentStatusInternal(
            instance,
            paymentConfiguration,
            taskId,
            language,
            persistUpdates: false,
            cancellationToken
        );
    }

    private async Task<PaymentInformation> CheckPaymentStatusInternal(
        Instance instance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string taskId,
        string? language,
        bool persistUpdates,
        CancellationToken cancellationToken
    )
    {
        var (instanceOwnerPartyId, instanceGuid) = InstanceLogIds.Of(instance);
        _logger.LogInformation(
            "Checking payment status for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
            instanceOwnerPartyId,
            instanceGuid
        );

        var orderDetailsCalculator = _appImplementationFactory.Get<IOrderDetailsCalculator>();
        if (orderDetailsCalculator == null)
        {
            throw new PaymentException(
                "You must add an implementation of the IOrderDetailsCalculator interface to the DI container. See payment related documentation."
            );
        }

        string dataTypeId = paymentConfiguration.PaymentDataType;
        (Guid dataElementId, PaymentInformation? paymentInformation) = await _dataService.GetByType<PaymentInformation>(
            instance,
            dataTypeId,
            cancellationToken: cancellationToken
        );

        if (paymentInformation == null)
        {
            _logger.LogInformation(
                "No payment information stored yet for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}. Returning uninitialized result",
                instanceOwnerPartyId,
                instanceGuid
            );

            return new PaymentInformation
            {
                TaskId = taskId,
                Status = PaymentStatus.Uninitialized,
                OrderDetails = await orderDetailsCalculator.CalculateOrderDetails(
                    instance,
                    language,
                    cancellationToken
                ),
            };
        }

        if (paymentInformation.Status == PaymentStatus.Skipped)
        {
            _logger.LogInformation(
                "Payment status is {altinn.payment.status} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}. Won't ask payment processor for status",
                PaymentStatus.Skipped.ToString(),
                instanceOwnerPartyId,
                instanceGuid
            );

            return paymentInformation;
        }

        decimal totalPriceIncVat = paymentInformation.OrderDetails.TotalPriceIncVat;
        string paymentProcessorId = paymentInformation.OrderDetails.PaymentProcessorId;

        var paymentProcessors = _appImplementationFactory.GetAll<IPaymentProcessor>();
        IPaymentProcessor paymentProcessor =
            paymentProcessors.FirstOrDefault(p => p.PaymentProcessorId == paymentProcessorId)
            ?? throw new PaymentException($"Payment processor with ID '{paymentProcessorId}' not found.");

        PaymentDetails paymentDetails =
            paymentInformation.PaymentDetails
            ?? throw new PaymentException("Payment details unexpectedly missing from payment information.");

        (PaymentStatus paymentStatus, PaymentDetails updatedPaymentDetails) = await paymentProcessor.GetPaymentStatus(
            instance,
            paymentDetails.PaymentId,
            totalPriceIncVat,
            language,
            cancellationToken
        );

        paymentInformation.Status = paymentStatus;
        paymentInformation.PaymentDetails = updatedPaymentDetails;

        _logger.LogInformation(
            "Updated payment status is {altinn.payment.status} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
            paymentInformation.Status.ToString(),
            instanceOwnerPartyId,
            instanceGuid
        );

        if (persistUpdates)
        {
            await _dataService.UpdateJsonObject(
                new InstanceIdentifier(instance),
                dataTypeId,
                dataElementId,
                paymentInformation,
                cancellationToken: cancellationToken
            );
        }

        return paymentInformation;
    }

    /// <inheritdoc/>
    public async Task<string> HandlePaymentCompletedWebhook(
        Instance instance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        StorageAuthenticationMethod storageAuthenticationMethod,
        CancellationToken cancellationToken = default
    )
    {
        var (instanceOwnerPartyId, instanceGuid) = InstanceLogIds.Of(instance);
        _logger.LogInformation(
            "Checking payment status for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
            instanceOwnerPartyId,
            instanceGuid
        );

        string dataTypeId = paymentConfiguration.PaymentDataType;
        (Guid dataElementId, PaymentInformation? paymentInformation) = await _dataService.GetByType<PaymentInformation>(
            instance,
            dataTypeId,
            storageAuthenticationMethod,
            cancellationToken
        );

        if (paymentInformation == null)
        {
            _logger.LogWarning(
                "No payment information stored yet for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}. Returning uninitialized result",
                instanceOwnerPartyId,
                instanceGuid
            );

            return $"No payment information stored yet for instance {instance.Id}. Returning uninitialized result.";
        }

        decimal totalPriceIncVat = paymentInformation.OrderDetails.TotalPriceIncVat;
        string paymentProcessorId = paymentInformation.OrderDetails.PaymentProcessorId;

        if (paymentInformation.Status == PaymentStatus.Skipped)
        {
            _logger.LogWarning(
                "Payment status is 'Skipped' for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}. Won't ask payment processor for status",
                instanceOwnerPartyId,
                instanceGuid
            );

            return $"Payment status is 'Skipped' for instance {instance.Id}. Won't ask payment processor for status.";
        }

        var paymentProcessors = _appImplementationFactory.GetAll<IPaymentProcessor>();
        IPaymentProcessor paymentProcessor =
            paymentProcessors.FirstOrDefault(p => p.PaymentProcessorId == paymentProcessorId)
            ?? throw new PaymentException($"Payment processor with ID '{paymentProcessorId}' not found.");

        PaymentDetails paymentDetails =
            paymentInformation.PaymentDetails
            ?? throw new PaymentException("Payment details unexpectedly missing from payment information.");

        (PaymentStatus paymentStatus, PaymentDetails updatedPaymentDetails) = await paymentProcessor.GetPaymentStatus(
            instance,
            paymentDetails.PaymentId,
            totalPriceIncVat,
            language: null,
            cancellationToken
        );

        paymentInformation.Status = paymentStatus;
        paymentInformation.PaymentDetails = updatedPaymentDetails;

        _logger.LogInformation(
            "Updated payment status is {altinn.payment.status} for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
            paymentInformation.Status.ToString(),
            instanceOwnerPartyId,
            instanceGuid
        );

        await _dataService.UpdateJsonObject(
            new InstanceIdentifier(instance),
            dataTypeId,
            dataElementId,
            paymentInformation,
            storageAuthenticationMethod,
            cancellationToken
        );

        if (
            paymentStatus == PaymentStatus.Paid
            && instance.Process.CurrentTask.AltinnTaskType == AltinnTaskTypes.Payment
        )
        {
            await RunProcessNext(instance, storageAuthenticationMethod, cancellationToken);
        }
        return $"Payment status is {paymentStatus} for instance {instance.Id}.";
    }

    private async Task RunProcessNext(
        Instance instance,
        StorageAuthenticationMethod storageAuthenticationMethod,
        CancellationToken cancellationToken
    )
    {
        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            storageAuthenticationMethod,
            cancellationToken
        );
        using var client = _httpClientFactory.CreateClient();
        // Be reasonably generous with timeout since this involves process engine calls
        client.Timeout = TimeSpan.FromMinutes(5);
        client.BaseAddress = new Uri(_generalSettings.FormattedExternalAppBaseUrl(_app));
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            token.Value
        );

        using var content = new StringContent(
            """{"action":"confirm"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );
        using var response = await client.PutAsync($"instances/{instance.Id}/process/next", content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new PaymentException(
                $"Failed to advance process for instance {instance.Id} after payment completed webhook. Status code: {(int)response.StatusCode}"
            );
        }
    }

    /// <inheritdoc/>
    public async Task<PaymentStatus> GetPaymentStatus(
        Instance instance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        CancellationToken cancellationToken = default
    )
    {
        string dataTypeId = paymentConfiguration.PaymentDataType;
        (Guid _, PaymentInformation? paymentInformation) = await _dataService.GetByType<PaymentInformation>(
            instance,
            dataTypeId,
            cancellationToken: cancellationToken
        );

        if (paymentInformation == null)
        {
            throw new PaymentException("Payment information not found.");
        }

        return paymentInformation.Status;
    }

    private async Task CancelAndDelete(
        Instance instance,
        Guid dataElementId,
        PaymentInformation paymentInformation,
        CancellationToken cancellationToken
    )
    {
        var (instanceOwnerPartyId, instanceGuid) = InstanceLogIds.Of(instance);
        if (paymentInformation.Status == PaymentStatus.Paid)
        {
            _logger.LogDebug(
                "Payment already paid for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}. Aborting cancellation",
                instanceOwnerPartyId,
                instanceGuid
            );
            return;
        }

        if (paymentInformation.Status != PaymentStatus.Skipped)
        {
            string paymentProcessorId = paymentInformation.OrderDetails.PaymentProcessorId;
            var paymentProcessors = _appImplementationFactory.GetAll<IPaymentProcessor>();
            IPaymentProcessor paymentProcessor =
                paymentProcessors.FirstOrDefault(pp => pp.PaymentProcessorId == paymentProcessorId)
                ?? throw new PaymentException($"Payment processor with ID '{paymentProcessorId}' not found.");

            bool success = await paymentProcessor.TerminatePayment(instance, paymentInformation, cancellationToken);
            string paymentId = paymentInformation.PaymentDetails?.PaymentId ?? "missing";

            if (!success)
            {
                throw new PaymentException(
                    $"Unable to cancel existing {paymentProcessorId} payment with ID: {paymentId}."
                );
            }

            _logger.LogDebug(
                "Payment {altinn.payment.id} cancelled for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
                paymentId,
                instanceOwnerPartyId,
                instanceGuid
            );
        }

        // Once the processor has terminated the payment, the stale record must go regardless of the request's
        // fate: left behind, the next attempt would try to terminate the same payment again.
        await _dataService.DeleteById(
            new InstanceIdentifier(instance),
            dataElementId,
            cancellationToken: CancellationToken.None
        );
        _logger.LogDebug(
            "Payment information deleted for instance {altinn.instance.owner.party.id}/{altinn.instance.guid}",
            instanceOwnerPartyId,
            instanceGuid
        );
    }
}
