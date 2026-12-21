namespace Altinn.App.Core.Features;

partial class Telemetry
{
    // Attribute names that the API's logs use, for concepts that had no name before.
    internal static partial class InternalLabels
    {
        /// <summary>The method of an HTTP request, as the semantic conventions name it.</summary>
        internal const string HttpRequestMethod = "http.request.method";

        /// <summary>The route template of an endpoint, as the semantic conventions name it.</summary>
        internal const string HttpRoute = "http.route";

        /// <summary>A directory on the app's file system, as the semantic conventions name it.</summary>
        internal const string FileDirectory = "file.directory";

        /// <summary>
        /// What a request identified its instance owner by, such as <c>partyId</c>, <c>personNumber</c> or
        /// <c>organisationNumber</c>.
        /// </summary>
        internal const string InstanceOwnerLookupKind = "altinn.instance.owner.lookup.kind";

        /// <summary>
        /// The identifier a request looked its instance owner up by, when it identifies no person: a party ID, an
        /// organization number or an organization URN.
        /// </summary>
        internal const string InstanceOwnerLookupIdentifier = "altinn.instance.owner.lookup.identifier";

        /// <summary>The party type of the instance owner, such as <c>Person</c> or <c>Organisation</c>.</summary>
        internal const string InstanceOwnerPartyType = "altinn.instance.owner.party.type";

        /// <summary>The obligations of an authorization decision that were not met, as <c>id=value</c> pairs.</summary>
        internal const string AuthorizationFailedObligations = "altinn.authorization.failed_obligations";

        /// <summary>The type of an endpoint that scope authorization could not handle.</summary>
        internal const string AuthorizationScopeEndpointType = "altinn.authorization.scope.endpoint.type";

        /// <summary>The display name of an endpoint that scope authorization skipped.</summary>
        internal const string AuthorizationScopeEndpointName = "altinn.authorization.scope.endpoint.name";

        /// <summary>How many endpoints scope authorization found requirements for.</summary>
        internal const string AuthorizationScopeEndpointsCount = "altinn.authorization.scope.endpoints.count";

        /// <summary>Whether a workflow callback is its step's final wait check, so that a deferral fails it.</summary>
        internal const string ProcessCallbackIsFinalWaitCheck = "altinn.process.callback.is_final_wait_check";

        /// <summary>The ID of an external API that the app defines.</summary>
        internal const string ExternalApiId = "altinn.external_api.id";

        /// <summary>The ID of an options list, or the reference to a code list in the Altinn 3 library.</summary>
        internal const string OptionsId = "altinn.options.id";

        /// <summary>The payment provider's ID of a payment.</summary>
        internal const string PaymentId = "altinn.payment.id";
    }
}
