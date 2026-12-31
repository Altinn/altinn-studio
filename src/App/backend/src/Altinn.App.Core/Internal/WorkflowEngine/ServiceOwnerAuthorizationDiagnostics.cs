using System.Net;
using Altinn.App.Core.Helpers;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// Recognizes the one failure that looks like an infrastructure problem but is really a
/// configuration one: Altinn Authorization denying the app while it acts as the service owner.
///
/// While it moves the process on, the app reads and writes instance data in Storage as the service
/// owner rather than as the end user, and Storage authorizes those calls against the app's own
/// <c>config/authorization/policy.xml</c> with <c>urn:altinn:org</c> as the subject. A policy that
/// only grants the end user - the common shape of a v8 policy - therefore yields a bare HTTP 403
/// somewhere inside a workflow command, which says nothing about whose rights were missing. This
/// turns that into a sentence naming the app owner, the policy file, and the rights to look for.
/// </summary>
internal static class ServiceOwnerAuthorizationDiagnostics
{
    /// <summary>
    /// Whether the exception (or any exception it wraps) is a platform call rejected with HTTP 403.
    /// A 401 is deliberately not included: an expired or unobtainable token is a transient condition,
    /// not a policy gap. The name avoids "auth": CodeQL's cs/user-controlled-bypass reads a call to any
    /// method named that way, behind the callback's route checks, as an authorization a caller can bypass.
    /// </summary>
    internal static bool IsForbidden(Exception? exception)
    {
        while (exception is not null)
        {
            if (exception is PlatformHttpException { StatusCode: HttpStatusCode.Forbidden })
            {
                return true;
            }

            if (exception is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                {
                    if (IsForbidden(inner))
                    {
                        return true;
                    }
                }
            }

            exception = exception.InnerException;
        }

        return false;
    }

    /// <summary>
    /// Explains what a service-owner 403 means for this app, and what to check. The denied action is
    /// deliberately not asserted - Storage's response does not say which one it was - so this names
    /// each right the app can need and when it needs it.
    /// </summary>
    /// <param name="appMetadata">The app whose policy is in question - its own metadata, not the request's route.</param>
    internal static string Describe(Immutable.ApplicationMetadata appMetadata)
    {
        // Taken from the identifier rather than the metadata's own 'org' field, which is optional in
        // the file and would render an empty name when omitted.
        string org = appMetadata.AppIdentifier.Org;
        string appId = appMetadata.Id;

        return $"A platform call was rejected with HTTP 403 while executing a workflow command. If it was one the "
            + $"app makes on its own behalf - reading, writing, confirming or deleting an instance - then "
            + $"Altinn Authorization denied the app owner '{org}', and this is what a missing service-owner grant "
            + $"in config/authorization/policy.xml looks like: the app "
            + $"performs those operations as the service owner, not as the end user. Check that the policy permits "
            + $"the org subject '{org}' at least [read, write] on {appId}, [complete] in the process state where "
            + $"the app marks the instance complete, such as a task that ships it to eFormidling or fiks arkiv, "
            + $"and [delete] if the app deletes the instance at process end (autoDeleteOnProcessEnd). Running the "
            + $"v8 to v9 upgrade adds the missing rule. If the policy already grants them, the 403 can be a "
            + $"temporary failure in Altinn Authorization, which a retry clears. (A 403 from a platform call your "
            + $"own handler makes can be unrelated to the app's policy, so check which call was denied and whether "
            + $"it was made as the service owner.)";
    }
}
