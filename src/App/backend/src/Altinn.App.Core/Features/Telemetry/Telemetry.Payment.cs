using System.Diagnostics;
using Altinn.App.Core.Features.Payment;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartCalculateOrderDetailsActivity(IOrderDetailsCalculator calculator) =>
        ActivitySource
            .StartActivity("payment.calculate_order_details")
            ?.AddTag("altinn.payment.calculator.type", calculator.GetType().FullName);

    internal Activity? StartPaymentServiceActivity() => LibraryActivitySource.StartActivity("payment.start");
}
