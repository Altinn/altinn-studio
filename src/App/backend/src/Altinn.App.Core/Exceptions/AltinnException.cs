namespace Altinn.App.Core.Exceptions;

/// <summary>
/// Generic Altinn exception. Something went wrong, and it was thrown from Altinn code.
/// </summary>
public abstract class AltinnException : Exception
{
    /// <summary>Whether another attempt fails in the same way, so that somebody has to act first.</summary>
    internal bool IsPermanent { get; init; }

    /// <inheritdoc/>
    protected AltinnException() { }

    /// <inheritdoc/>
    protected AltinnException(string? message)
        : base(message) { }

    /// <inheritdoc/>
    protected AltinnException(string? message, Exception? innerException)
        : base(message, innerException) { }
}
