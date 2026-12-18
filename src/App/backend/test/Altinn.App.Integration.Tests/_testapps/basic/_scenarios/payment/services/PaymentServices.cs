using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors;
using Altinn.App.Core.Internal.Data;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TestApp.Shared;

namespace Altinn.App.Integration.Tests.Scenarios.Payment;

internal sealed class IntegrationPaymentProcessor : IPaymentProcessor, IEndpointConfigurator
{
    public const string Id = "integration-payment";
    public string PaymentProcessorId => Id;

    private readonly ConcurrentDictionary<string, PaymentStatus> _payments = new();

    private readonly ConcurrentDictionary<string, Barrier> _concurrentCheckouts = new();

    public void ConfigureEndpoints(WebApplication app)
    {
        app.MapPost(
            "/test/payment/race/{partyId}/{instanceId}",
            (string partyId, string instanceId) =>
            {
                _concurrentCheckouts[$"{partyId}/{instanceId}"] = new Barrier(2);
                return Results.Ok();
            }
        );
        app.MapPost(
            "/test/payment/complete/{paymentId}",
            (string paymentId) =>
                _payments.TryUpdate(paymentId, PaymentStatus.Paid, PaymentStatus.Created)
                    ? Results.Ok()
                    : Results.Conflict()
        );
    }

    public Task<PaymentDetails> StartPayment(
        Instance instance,
        OrderDetails orderDetails,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        // Both requests must have read the same empty order before either tries to save the checkout.
        if (_concurrentCheckouts.TryGetValue(instance.Id, out var barrier))
        {
            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10), cancellationToken))
                throw new TimeoutException("The second checkout did not arrive.");
            _concurrentCheckouts.TryRemove(instance.Id, out _);
        }
        string paymentId = Guid.NewGuid().ToString();
        _payments[paymentId] = PaymentStatus.Created;
        return Task.FromResult(Details(paymentId));
    }

    public Task<bool> TerminatePayment(
        Instance instance,
        PaymentInformation paymentInformation,
        CancellationToken cancellationToken = default
    ) =>
        Task.FromResult(
            _payments.TryUpdate(
                paymentInformation.PaymentDetails?.PaymentId
                    ?? throw new InvalidOperationException("The payment to terminate has no payment ID."),
                PaymentStatus.Cancelled,
                PaymentStatus.Created
            )
        );

    public Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(
        Instance instance,
        string paymentId,
        decimal expectedTotalIncVat,
        string? language,
        CancellationToken cancellationToken = default
    ) => Task.FromResult((_payments[paymentId], Details(paymentId)));

    private static PaymentDetails Details(string id) =>
        new() { PaymentId = id, RedirectUrl = $"https://payments.example.test/{id}" };
}

/// <summary>200 NOK plus 25% VAT per item, for the quantity on the form.</summary>
internal sealed class QuantityOrderCalculator(IDataClient dataClient) : IOrderDetailsCalculator
{
    public const decimal UnitPriceExVat = 200;

    public async Task<OrderDetails> CalculateOrderDetails(
        Instance instance,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        DataElement modelElement = instance.Data.Single(dataElement => dataElement.DataType == "model");
        object model = await dataClient.GetFormData(instance, modelElement, cancellationToken: cancellationToken);
        object? quantityValue = model.GetType().GetProperty("quantity")?.GetValue(model);
        if (
            quantityValue is not decimal quantity
            || quantity is < 0 or > 1000
            || quantity != decimal.Truncate(quantity)
        )
            throw new InvalidOperationException(
                $"The quantity must be a whole number from 0 to 1000, not {quantityValue ?? "missing"}."
            );

        return new OrderDetails
        {
            PaymentProcessorId = IntegrationPaymentProcessor.Id,
            Currency = "NOK",
            OrderReference = instance.Id,
            Receiver = new PaymentReceiver { Name = "Integration test receiver" },
            OrderLines =
            [
                new PaymentOrderLine
                {
                    Id = "item",
                    Name = "Item",
                    PriceExVat = UnitPriceExVat,
                    Quantity = (int)quantity,
                    VatPercent = 25,
                },
            ],
        };
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<IntegrationPaymentProcessor>();
        services.AddSingleton<IEndpointConfigurator>(sp => sp.GetRequiredService<IntegrationPaymentProcessor>());
        services.AddSingleton<IPaymentProcessor>(sp => sp.GetRequiredService<IntegrationPaymentProcessor>());
        services.AddTransient<IOrderDetailsCalculator, QuantityOrderCalculator>();
    }
}
