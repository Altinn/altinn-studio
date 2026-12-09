using Altinn.App.Core.Internal.Sign;

namespace Altinn.App.Core.Features.Signing;

/// <summary>
/// The sign action checks the signer and defers the sign of a task's own form data here. <c>process/next</c> then
/// prepares the sign with the user's token, together with the task's final form data, validates the instance as the
/// sign leaves it, and submits.
/// </summary>
internal sealed class SignAndSubmitDeferral
{
    /// <summary>
    /// The sign the request prepares, or null when the action deferred none.
    /// </summary>
    public SignatureContext? Signature { get; private set; }

    /// <summary>
    /// What the action does once the process has moved on with the sign, such as sending the signing receipt. It gets
    /// the content the transition committed, by data element, for the elements it wrote.
    /// </summary>
    public Func<IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>>, CancellationToken, Task>? AfterSubmit
    {
        get;
        private set;
    }

    /// <summary>
    /// Defers the sign to the request.
    /// </summary>
    public void Defer(
        SignatureContext signature,
        Func<IReadOnlyDictionary<Guid, ReadOnlyMemory<byte>>, CancellationToken, Task>? afterSubmit
    )
    {
        Signature = signature;
        AfterSubmit = afterSubmit;
    }
}
