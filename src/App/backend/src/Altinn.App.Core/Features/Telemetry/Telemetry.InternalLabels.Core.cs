namespace Altinn.App.Core.Features;

partial class Telemetry
{
    // Attribute names that logs in Altinn.App.Core's platform clients, eFormidling, prefill and helpers use.
    internal static partial class InternalLabels
    {
        /// <summary>The .NET type of an app's data model, such as <c>Altinn.App.Models.Skjema</c>.</summary>
        internal const string DataModelType = "altinn.data.model.type";

        /// <summary>How the app classifies an eFormidling shipment: <c>pending</c>, <c>delivered</c> or <c>failed</c>.</summary>
        internal const string EFormidlingDeliveryState = "altinn.eformidling.delivery_state";

        /// <summary>The integrasjonspunkt's status of an eFormidling shipment, such as <c>levert</c>.</summary>
        internal const string EFormidlingStatus = "altinn.eformidling.status";

        /// <summary>Every status the integrasjonspunkt reported for an eFormidling shipment, comma-separated.</summary>
        internal const string EFormidlingReportedStatuses = "altinn.eformidling.reported_statuses";
    }
}
