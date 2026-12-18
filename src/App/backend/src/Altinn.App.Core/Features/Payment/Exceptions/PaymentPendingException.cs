using Altinn.App.Core.Internal.Data;

namespace Altinn.App.Core.Features.Payment.Exceptions;

// A processor can refuse termination while it is still completing the charge.
internal sealed class PaymentPendingException()
    : InstanceStateConflictException(
        "The payment processor has not confirmed payment or cancellation. Try again shortly."
    );
