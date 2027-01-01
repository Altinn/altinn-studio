using System;

namespace Altinn.Studio.Designer.Exceptions.Options;

/// <summary>
/// Thrown when Designer cannot tell which components use the app's code lists. A code list is then neither deleted
/// nor renamed, since a component might still use it.
/// </summary>
public class OptionListUsageUnknownException : Exception
{
    /// <inheritdoc/>
    public OptionListUsageUnknownException() { }

    /// <inheritdoc/>
    public OptionListUsageUnknownException(string message)
        : base(message) { }

    /// <inheritdoc/>
    public OptionListUsageUnknownException(string message, Exception innerException)
        : base(message, innerException) { }
}
