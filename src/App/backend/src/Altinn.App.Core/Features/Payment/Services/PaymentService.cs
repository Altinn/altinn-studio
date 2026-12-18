using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Internal.Storage;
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
    private readonly InstanceDataUnitOfWorkInitializer _dataInitializer;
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
        InstanceDataUnitOfWorkInitializer dataInitializer,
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
        _dataInitializer = dataInitializer;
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
        IInstanceDataMutator data,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        Instance instance = data.Instance;
        using var activity = _telemetry?.StartPaymentServiceActivity();
        try
        {
            _logger.LogInformation("Starting payment for instance {InstanceId}.", instance.Id);

            var orderDetailsCalculator = _appImplementationFactory.Get<IOrderDetailsCalculator>();
            if (orderDetailsCalculator == null)
            {
                throw new PaymentException(
                    "You must add an implementation of the IOrderDetailsCalculator interface to the DI container. See payment related documentation."
                );
            }

            string dataTypeId = paymentConfiguration.PaymentDataType;

            var element = data.GetDataElementsForType(dataTypeId).SingleOrDefault();
            if (element is not null)
            {
                var existingPaymentInformation = await PaymentProcessTask.ReadPaymentInformation(data, element);
                await PaymentProcessors.CancelUnlessPaid(
                    _appImplementationFactory,
                    instance,
                    existingPaymentInformation,
                    language,
                    cancellationToken
                );
                if (existingPaymentInformation.Status == PaymentStatus.Paid)
                {
                    return (existingPaymentInformation, true);
                }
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
            IPaymentProcessor paymentProcessor = _appImplementationFactory.GetPaymentProcessor(
                orderDetails.PaymentProcessorId
            );

            PaymentDetails? startedPayment =
                orderDetails.TotalPriceIncVat > 0
                    ? await paymentProcessor.StartPayment(instance, orderDetails, language, cancellationToken)
                    : null;

            _logger.LogInformation(
                startedPayment != null
                    ? "Payment started successfully using {PaymentProcessorId} for instance {InstanceId}."
                    : "Skipping starting payment using {PaymentProcessorId} since order sum is zero for instance {InstanceId}.",
                paymentProcessor.PaymentProcessorId,
                instance.Id
            );

            PaymentInformation paymentInformation = new()
            {
                TaskId = instance.Process.CurrentTask.ElementId,
                TaskFlow = instance.Process.CurrentTask.Flow,
                Status = startedPayment != null ? PaymentStatus.Created : PaymentStatus.Skipped,
                OrderDetails = orderDetails,
                PaymentDetails = startedPayment,
            };

            // Only the action whose version check succeeds may return its checkout URL to the payer.
            PaymentProcessTask.StorePaymentInformation(data, dataTypeId, element, paymentInformation);
            return (paymentInformation, false);
        }
        catch (Exception ex)
        {
            activity?.Errored(ex);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<PaymentInformation> CheckAndStorePaymentStatus(
        InstanceWithStorageMetadata fetchedInstance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        Instance instance = fetchedInstance.Instance;
        string taskId =
            instance.Process?.CurrentTask?.ElementId ?? throw new PaymentException("Instance has no current task.");
        var data = await _dataInitializer.Init(instance, fetchedInstance.Metadata, taskId, language);
        return await RefreshStoredPayment(data, paymentConfiguration, webhookPaymentId: null, cancellationToken)
            ?? await PreviewOrder(instance, taskId, language, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<PaymentInformation> CheckPaymentStatus(
        Instance instance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string taskId,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        (_, PaymentInformation? payment) = await _dataService.GetByType<PaymentInformation>(
            instance,
            paymentConfiguration.PaymentDataType,
            cancellationToken: cancellationToken
        );
        if (payment is null || payment.TaskId != taskId)
        {
            return await PreviewOrder(instance, taskId, language, cancellationToken);
        }

        await RefreshStatus(instance, payment, language, cancellationToken);
        return payment;
    }

    private async Task<PaymentInformation> PreviewOrder(
        Instance instance,
        string taskId,
        string? language,
        CancellationToken cancellationToken
    )
    {
        var calculator =
            _appImplementationFactory.Get<IOrderDetailsCalculator>()
            ?? throw new PaymentException(
                "You must add an implementation of the IOrderDetailsCalculator interface to the DI container. See payment related documentation."
            );

        return new PaymentInformation
        {
            TaskId = taskId,
            Status = PaymentStatus.Uninitialized,
            OrderDetails = await calculator.CalculateOrderDetails(instance, language, cancellationToken),
        };
    }

    /// <inheritdoc/>
    public async Task<string> HandlePaymentCompletedWebhook(
        InstanceWithStorageMetadata fetchedInstance,
        ValidAltinnPaymentConfiguration paymentConfiguration,
        string paymentId,
        CancellationToken cancellationToken = default
    )
    {
        Instance instance = fetchedInstance.Instance;
        var data = await _dataInitializer.Init(
            instance,
            fetchedInstance.Metadata,
            instance.Process.CurrentTask.ElementId,
            language: null,
            StorageAuthenticationMethod.ServiceOwner()
        );
        PaymentInformation? payment = await RefreshStoredPayment(
            data,
            paymentConfiguration,
            paymentId,
            cancellationToken
        );
        if (payment is null)
        {
            return "The notification does not match the current payment.";
        }

        if (
            payment.Status == PaymentStatus.Paid
            && payment.TaskFlow is int flow
            && flow == instance.Process.CurrentTask.Flow
        )
        {
            // The previous delivery may have saved the payment but failed to confirm the task.
            await RunProcessNext(instance, data.StorageVersions, cancellationToken);
        }

        return $"Payment status is {payment.Status} for instance {instance.Id}.";
    }

    private async Task<PaymentInformation?> RefreshStoredPayment(
        InstanceDataUnitOfWork data,
        ValidAltinnPaymentConfiguration configuration,
        string? webhookPaymentId,
        CancellationToken cancellationToken
    )
    {
        var element = data.GetDataElementsForType(configuration.PaymentDataType).SingleOrDefault();
        if (element is null)
        {
            return null;
        }

        var payment = await PaymentProcessTask.ReadPaymentInformation(data, element);
        if (
            payment.TaskId != data.TaskId
            || (webhookPaymentId is not null && payment.PaymentDetails?.PaymentId != webhookPaymentId)
        )
        {
            return null;
        }

        var previousStatus = payment.Status;
        var previousDetails = payment.PaymentDetails;
        await RefreshStatus(data.Instance, payment, data.Language, cancellationToken);
        // An unchanged poll must not invalidate the instance version a concurrent confirmation uses.
        if (previousStatus != payment.Status || !SamePaymentDetails(previousDetails, payment.PaymentDetails))
        {
            PaymentProcessTask.StorePaymentInformation(data, configuration.PaymentDataType, element, payment);
            try
            {
                await data.SaveChanges(
                    data.GetDataElementChanges(initializeAltinnRowId: false),
                    requireInstanceVersion: true
                );
            }
            catch (StorageProcessStatusConflictException exception)
            {
                throw new InstanceDataStaleException(exception);
            }
        }
        return payment;
    }

    private static bool SamePaymentDetails(PaymentDetails? previous, PaymentDetails? current)
    {
        if (ReferenceEquals(previous, current))
        {
            return true;
        }

        // The checkout URL reflects the language of the current request.
        static JsonNode? StoredFields(PaymentDetails? details)
        {
            var fields = JsonSerializer.SerializeToNode(details)?.AsObject();
            fields?.Remove(nameof(PaymentDetails.RedirectUrl));
            return fields;
        }

        return JsonNode.DeepEquals(StoredFields(previous), StoredFields(current));
    }

    private async Task RefreshStatus(
        Instance instance,
        PaymentInformation payment,
        string? language,
        CancellationToken cancellationToken
    )
    {
        if (payment.IsSettled())
        {
            return;
        }

        string paymentId =
            payment.PaymentDetails?.PaymentId
            ?? throw new PaymentException("Payment details unexpectedly missing from payment information.");
        var processor = _appImplementationFactory.GetPaymentProcessor(payment.OrderDetails.PaymentProcessorId);
        var (status, details) = await processor.GetPaymentStatus(
            instance,
            paymentId,
            payment.OrderDetails.TotalPriceIncVat,
            language,
            cancellationToken
        );
        if (details.PaymentId != paymentId)
        {
            throw new PaymentException("The processor returned a different payment than the one requested.");
        }
        payment.Status = status;
        payment.PaymentDetails = details;
    }

    private async Task RunProcessNext(
        Instance instance,
        StorageVersionMetadata versions,
        CancellationToken cancellationToken
    )
    {
        JwtToken token = await _authenticationTokenResolver.GetAccessToken(
            StorageAuthenticationMethod.ServiceOwner(),
            cancellationToken
        );
        using var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromMinutes(5);
        client.BaseAddress = new Uri(_generalSettings.FormattedExternalAppBaseUrl(_app));
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            token.Value
        );

        // A second delivery may already have advanced the process by the time this request reaches the app.
        int version = versions.InstanceVersion ?? throw new PaymentException("Missing instance version after payment.");
        StoragePreconditionHeaders.Add(
            client.DefaultRequestHeaders,
            new StorageWritePreconditions(InstanceVersion: version)
        );
        using var content = new StringContent(
            """{"action":"confirm"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );
        using var response = await client.PutAsync($"instances/{instance.Id}/process/next", content, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            // Payment is already stored. Repeated delivery cannot grant permission to confirm the task.
            _logger.LogInformation(
                "Payment was recorded for {InstanceId}, but the service owner could not confirm task {TaskId}. Check the app policy for the confirm action. The payer can still confirm in the form.",
                instance.Id,
                instance.Process.CurrentTask.ElementId
            );
            return;
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new PaymentException(
                $"Failed to advance process for instance {instance.Id} after payment completed webhook ({response.StatusCode})."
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
}
