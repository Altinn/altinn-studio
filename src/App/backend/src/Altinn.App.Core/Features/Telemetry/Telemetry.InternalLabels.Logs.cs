namespace Altinn.App.Core.Features;

partial class Telemetry
{
    // Attribute names that logs share with spans. Log templates name their values with these, such as
    // "Instance {altinn.instance.owner.party.id}/{altinn.instance.guid}", so a query finds a value under the
    // same name in every signal. A placeholder that isn't the value of a label constant fails a test.
    internal static partial class InternalLabels
    {
        /// <summary>A party that is neither the instance owner nor the user, such as a signee.</summary>
        internal const string PartyId = "altinn.party.id";

        /// <summary>The UUID of a party that is neither the instance owner nor the user.</summary>
        internal const string PartyUuid = "altinn.party.uuid";

        /// <summary>The UUID of the instance owner's party.</summary>
        internal const string InstanceOwnerPartyUuid = "altinn.instance.owner.party.uuid";

        /// <summary>The Altinn task type of a process task, such as <c>data</c> or <c>signing</c>.</summary>
        internal const string ProcessTaskType = "altinn.process.task.type";

        /// <summary>The status code of an HTTP response the app received.</summary>
        internal const string HttpResponseStatusCode = "http.response.status_code";

        /// <summary>Why something failed, in free text.</summary>
        internal const string FailureReason = "altinn.failure.reason";

        /// <summary>The class of the app's validator that rejected an instantiation.</summary>
        internal const string InstantiationValidator = "altinn.instantiation.validator";

        /// <summary>The ID of a component in the app's layouts.</summary>
        internal const string LayoutComponentId = "altinn.layout.component.id";

        /// <summary>How many components of type Custom a PDF leaves out.</summary>
        internal const string PdfUnprintedComponentsCount = "altinn.pdf.unprinted_components.count";

        /// <summary>The URL of an outbound request, without its query string.</summary>
        internal const string UrlFull = "url.full";

        /// <summary>The host of a service the app calls.</summary>
        internal const string ServerAddress = "server.address";
    }
}
