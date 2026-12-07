using Altinn.App.Core.Exceptions;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// The tamper-evident envelope a forwarded message travels in: the forwarder wraps, the receive step
/// unwraps, the engine stores it opaquely. The domain (<see cref="SigningPurpose.MailboxDeliveryV1"/>) binds
/// the mailbox id, service task type and idempotency key — each closing a distinct replay move. It proves
/// round-tripping, not trustworthiness: the body remains untrusted input. The body is encrypted inside the envelope
/// when the app encrypts what it hands the engine, as <see cref="WorkflowDataEncryptor"/> describes, bound to the same
/// delivery: a retry encrypts the same way, and equal bodies for other deliveries do not.
/// </summary>
internal sealed class MailboxDeliveryEnvelope(WorkflowStateSigner signer, WorkflowDataEncryptor encryptor)
{
    /// <exception cref="Authentication.WorkflowCallbackSecretNotFoundException">
    /// The app has no usable <c>WorkflowEngineCallback</c> code to sign with.
    /// </exception>
    public string Wrap(string payload, Guid mailboxId, string serviceTaskType, string idempotencyKey)
    {
        SigningDomain domain = SigningDomain.MailboxDelivery(mailboxId, serviceTaskType, idempotencyKey);
        return signer.Sign(encryptor.Protect(payload, WorkflowDataKind.MailboxDelivery, domain.Tag), domain);
    }

    /// <summary>
    /// Every argument is read from the <em>delivered</em> callback and covered by the signature, so verification
    /// is what makes them trustworthy.
    /// </summary>
    /// <exception cref="MailboxDeliveryEnvelopeException">
    /// Not an envelope this app signed for exactly this message — never wrapped, altered, another app's,
    /// another mailbox's or handler's, a different key, or a code that has since expired.
    /// </exception>
    public string Unwrap(string payload, Guid mailboxId, string serviceTaskType, string idempotencyKey)
    {
        try
        {
            SigningDomain domain = SigningDomain.MailboxDelivery(mailboxId, serviceTaskType, idempotencyKey);
            return encryptor.Unprotect(signer.Verify(payload, domain), WorkflowDataKind.MailboxDelivery, domain.Tag);
        }
        catch (WorkflowCallbackStateException ex)
        {
            throw new MailboxDeliveryEnvelopeException(
                "The delivered message payload is not a valid delivery envelope signed by this app for this message.",
                ex
            );
        }
    }
}

internal sealed class MailboxDeliveryEnvelopeException(string message, Exception? innerException = null)
    : AltinnException(message, innerException);
