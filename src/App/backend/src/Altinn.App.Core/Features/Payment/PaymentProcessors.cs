using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Processors;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features.Payment;

internal static class PaymentProcessors
{
    public static IPaymentProcessor GetPaymentProcessor(
        this AppImplementationFactory implementations,
        string processorId
    ) =>
        implementations.GetAll<IPaymentProcessor>().FirstOrDefault(p => p.PaymentProcessorId == processorId)
        ?? throw new PaymentException($"Payment processor with ID '{processorId}' not found.");

    /// <summary>
    /// A checkout can complete while the user goes back or starts a new payment. Keep its record unless the
    /// processor confirms it can no longer take payment.
    /// </summary>
    public static async Task CancelUnlessPaid(
        AppImplementationFactory implementations,
        Instance instance,
        PaymentInformation payment,
        string? language,
        CancellationToken cancellationToken
    )
    {
        if (
            payment.Status is PaymentStatus.Paid or PaymentStatus.Skipped or PaymentStatus.Cancelled
            || (payment.Status == PaymentStatus.Failed && payment.PaymentDetails?.PaymentId is null)
        )
        {
            return;
        }

        string paymentId = payment.PaymentDetails?.PaymentId ?? throw new PaymentException("Payment ID is missing.");
        string processorId = payment.OrderDetails.PaymentProcessorId;
        IPaymentProcessor processor = implementations.GetPaymentProcessor(processorId);

        if (await processor.TerminatePayment(instance, payment, cancellationToken))
        {
            payment.Status = PaymentStatus.Cancelled;
            return;
        }

        var (status, details) = await processor.GetPaymentStatus(
            instance,
            paymentId,
            payment.OrderDetails.TotalPriceIncVat,
            language,
            cancellationToken
        );
        if (status is not (PaymentStatus.Paid or PaymentStatus.Cancelled) || details.PaymentId != paymentId)
        {
            throw new PaymentException($"Unable to cancel existing {processorId} payment with ID: {paymentId}.");
        }

        payment.Status = status;
        payment.PaymentDetails = details;
    }
}
