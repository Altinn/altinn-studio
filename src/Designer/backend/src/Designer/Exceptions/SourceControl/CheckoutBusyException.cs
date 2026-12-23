using System;

namespace Altinn.Studio.Designer.Exceptions.SourceControl;

/// <summary>
/// Something else worked on a developer's checkout for longer than it was worth waiting for.
/// </summary>
public class CheckoutBusyException(string message, Exception innerException)
    : TimeoutException(message, innerException);
