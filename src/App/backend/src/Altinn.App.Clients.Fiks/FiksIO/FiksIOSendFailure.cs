using KS.Fiks.ASiC_E;
using KS.Fiks.ASiC_E.Model;
using KS.Fiks.IO.Send.Client.Exceptions;

namespace Altinn.App.Clients.Fiks.FiksIO;

/// <summary>
/// Classifies a failed Fiks IO send along two axes. First, deterministic or not: only a failure that
/// provably fails identically on every retry may be classified here at all — everything else, Maskinporten
/// and transport failures included, retries, since either can heal (an outage passes; even a genuine
/// Maskinporten refusal heals under key rollover or clock skew). Second, who remediates a deterministic
/// failure: a <em>case-level</em> one (<see cref="IsRecipientNotFound"/> — the recipient comes from the
/// instance's own data) ends the task down <c>errorHandling</c>, while an <em>app-level</em> one
/// (<see cref="IsCredentialsRefused"/>, <see cref="IsMessageRefused"/> — problems no citizen action helps) fails
/// the workflow as a plain permanent stage failure, leaving the reply address open so a resume after the fix
/// re-runs the send and its answers arrive as usual. Misclassifying either way is harmful: a false "deterministic"
/// ends the task or fails over a passing outage, and ending the task over an app-level failure closes the reply
/// address the resumed send's answers would need.
/// </summary>
internal static class FiksIOSendFailure
{
    /// <summary>
    /// Fiks IO refused the app's integration credentials. App-level: fixed by the app owner, then the
    /// workflow is resumed.
    /// </summary>
    public static bool IsCredentialsRefused(Exception exception) => exception is FiksIOSendUnauthorizedException;

    /// <summary>
    /// The recipient account cannot be sent to: the catalog has no public key for it, or the account id is empty.
    /// Case-level: the address came from the instance's own data, so the task ends.
    /// </summary>
    public static bool IsRecipientNotFound(Exception exception) =>
        exception is FiksIOSendPublicKeyNotFoundException or ArgumentException { ParamName: EmptyRecipientParamName };

    /// <summary>
    /// The Fiks IO client's package writer refused a payload file name.
    /// The app owner must fix the payload generator before resuming the workflow.
    /// </summary>
    public static bool IsMessageRefused(Exception exception)
    {
        // KS checks for a missing name before AddEntry, which throws plain ArgumentException
        // for invalid, reserved or duplicate names. Unrelated KS argument errors can be retryable.
        var site = exception.TargetSite;
        if (exception is ArgumentNullException { ParamName: "fileName" })
            return site?.DeclaringType == typeof(MimeTypeExtractor)
                && site.Name == nameof(MimeTypeExtractor.ExtractMimeType);

        return exception.GetType() == typeof(ArgumentException)
            && site?.DeclaringType == typeof(AsiceArchive)
            && site.Name == nameof(AsiceArchive.AddEntry);
    }

    // The parameter the Fiks IO catalog lookup names when the recipient account id is empty.
    private const string EmptyRecipientParamName = "receiverAccountId";
}
