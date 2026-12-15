using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

public sealed record StartedPayment(string PaymentId, string InstanceId, decimal TotalPriceIncVat, int Quantity);

public sealed record StatusCheck(string PaymentId, decimal ExpectedTotalIncVat);

public sealed record PaymentProviderState(
    StartedPayment[] Started,
    string[] Terminated,
    string[] Calls,
    StatusCheck[] StatusChecks,
    Dictionary<string, PaymentStatus> Statuses
);

/// <summary>
/// The payment provider's side: the payments it holds and their status. The test plays the payer, who completes a
/// payment at the provider, by calling <c>/test/payment/complete/{paymentId}</c>.
/// </summary>
internal sealed class FakePaymentProvider : IEndpointConfigurator
{
    private readonly object _gate = new();
    private readonly List<StartedPayment> _started = [];
    private readonly List<string> _terminated = [];
    private readonly List<string> _calls = [];
    private readonly List<StatusCheck> _statusChecks = [];
    private readonly Dictionary<string, PaymentStatus> _statuses = [];

    // Not reset between tests: a transition a previous test left queued must not reach a payment started later.
    private int _lastPaymentNumber;

    public void ConfigureEndpoints(WebApplication app)
    {
        app.MapPost(
            "/test/payment/reset",
            () =>
            {
                lock (_gate)
                {
                    _started.Clear();
                    _terminated.Clear();
                    _calls.Clear();
                    _statusChecks.Clear();
                    _statuses.Clear();
                }
                return Results.Ok();
            }
        );
        app.MapGet(
            "/test/payment/state",
            () =>
            {
                lock (_gate)
                {
                    return Results.Ok(
                        new PaymentProviderState(
                            _started.ToArray(),
                            _terminated.ToArray(),
                            _calls.ToArray(),
                            _statusChecks.ToArray(),
                            new Dictionary<string, PaymentStatus>(_statuses)
                        )
                    );
                }
            }
        );
        app.MapPost(
            "/test/payment/complete/{paymentId}",
            (string paymentId) =>
            {
                lock (_gate)
                {
                    if (!_statuses.TryGetValue(paymentId, out PaymentStatus status))
                        return Results.NotFound();
                    if (status != PaymentStatus.Created)
                        return Results.Conflict($"Payment {paymentId} is {status}");
                    _statuses[paymentId] = PaymentStatus.Paid;
                }
                return Results.Ok();
            }
        );
    }

    public string Start(Instance instance, decimal total, int quantity)
    {
        lock (_gate)
        {
            string paymentId = $"integration-payment-{++_lastPaymentNumber}";
            _started.Add(new StartedPayment(paymentId, instance.Id, total, quantity));
            _calls.Add($"start:{paymentId}");
            _statuses[paymentId] = PaymentStatus.Created;
            return paymentId;
        }
    }

    public bool Terminate(string paymentId)
    {
        lock (_gate)
        {
            _terminated.Add(paymentId);
            _calls.Add($"terminate:{paymentId}");
            if (!_statuses.TryGetValue(paymentId, out PaymentStatus status) || status == PaymentStatus.Paid)
                return false;
            _statuses[paymentId] = PaymentStatus.Cancelled;
            return true;
        }
    }

    public PaymentStatus Check(string paymentId, decimal expectedTotal)
    {
        lock (_gate)
        {
            _statusChecks.Add(new StatusCheck(paymentId, expectedTotal));
            return _statuses.TryGetValue(paymentId, out PaymentStatus status) ? status : PaymentStatus.Failed;
        }
    }
}

internal sealed class IntegrationPaymentProcessor(FakePaymentProvider provider) : IPaymentProcessor
{
    public const string Id = "integration-payment";

    public string PaymentProcessorId => Id;

    public Task<PaymentDetails> StartPayment(
        Instance instance,
        OrderDetails orderDetails,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        int quantity = orderDetails.OrderLines.Sum(line => line.Quantity);
        string paymentId = provider.Start(instance, orderDetails.TotalPriceIncVat, quantity);
        return Task.FromResult(
            new PaymentDetails { PaymentId = paymentId, RedirectUrl = $"https://payments.example.test/{paymentId}" }
        );
    }

    public Task<bool> TerminatePayment(
        Instance instance,
        PaymentInformation paymentInformation,
        CancellationToken cancellationToken = default
    ) => Task.FromResult(provider.Terminate(paymentInformation.PaymentDetails!.PaymentId));

    public Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(
        Instance instance,
        string paymentId,
        decimal expectedTotalIncVat,
        string? language,
        CancellationToken cancellationToken = default
    )
    {
        PaymentStatus status = provider.Check(paymentId, expectedTotalIncVat);
        var details = new PaymentDetails
        {
            PaymentId = paymentId,
            RedirectUrl = $"https://payments.example.test/{paymentId}",
            PaymentType = status == PaymentStatus.Paid ? "CARD" : null,
        };
        return Task.FromResult((status, details));
    }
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
        decimal quantity = (decimal)model.GetType().GetProperty("quantity")!.GetValue(model)!;
        if (quantity is < 0 or > 1000 || quantity != decimal.Truncate(quantity))
            throw new InvalidOperationException($"The quantity must be a whole number from 0 to 1000, not {quantity}.");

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
        services.AddSingleton<FakePaymentProvider>();
        services.AddSingleton<IEndpointConfigurator>(sp => sp.GetRequiredService<FakePaymentProvider>());
        services.AddTransient<IPaymentProcessor, IntegrationPaymentProcessor>();
        services.AddTransient<IOrderDetailsCalculator, QuantityOrderCalculator>();
        PaymentsCallbackCode.Register(services);
    }
}

/// <summary>
/// Gives the Nets webhook endpoint a secret the test knows. The payments callback code comes only from the
/// provisioned app-codes file, which studioctl writes without one for every local run, so it is added after that
/// file is read. The settings type is internal to the app libraries, hence the reflection.
/// </summary>
internal static class PaymentsCallbackCode
{
    public const string Code = "integration-payments-callback-code";

    public static void Register(IServiceCollection services)
    {
        Type settingsType = typeof(IPaymentProcessor).Assembly.GetType(
            "Altinn.App.Core.Infrastructure.Clients.Secrets.AppCodesSettings",
            throwOnError: true
        )!;
        typeof(PaymentsCallbackCode)
            .GetMethod(nameof(AddCode), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(settingsType)
            .Invoke(null, [services]);
    }

    private static void AddCode<TSettings>(IServiceCollection services)
        where TSettings : class =>
        services.PostConfigure<TSettings>(settings =>
        {
            PropertyInfo codesProperty = typeof(TSettings).GetProperty("PaymentsCallback")!;
            var codes = (System.Collections.IList?)codesProperty.GetValue(settings);
            if (codes is null)
            {
                codes = (System.Collections.IList)Activator.CreateInstance(codesProperty.PropertyType)!;
                codesProperty.SetValue(settings, codes);
            }
            Type codeType = codesProperty.PropertyType.GetGenericArguments()[0];
            object code = Activator.CreateInstance(codeType, nonPublic: true)!;
            codeType.GetProperty("Id")!.SetValue(code, "integration-payments-callback");
            codeType.GetProperty("Code")!.SetValue(code, Code);
            codeType.GetProperty("IssuedAt")!.SetValue(code, DateTimeOffset.UnixEpoch);
            codeType.GetProperty("ExpiresAt")!.SetValue(code, DateTimeOffset.MaxValue);
            codes.Add(code);
        });
}
