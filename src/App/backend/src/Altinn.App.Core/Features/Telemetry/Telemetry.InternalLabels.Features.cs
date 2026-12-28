namespace Altinn.App.Core.Features;

partial class Telemetry
{
    // Attribute names that logs in Features use, for concepts that had no name yet. See
    // Telemetry.InternalLabels.Logs.cs.
    internal static partial class InternalLabels
    {
        /// <summary>The name of a file, without its directory, such as a provisioned secret file.</summary>
        internal const string FileName = "file.name";

        /// <summary>The directory a file is in.</summary>
        internal const string FileDirectory = "file.directory";

        /// <summary>The scopes of a Maskinporten token request, separated by spaces.</summary>
        internal const string MaskinportenScopes = "altinn.maskinporten.scopes";

        /// <summary>The issuer that the Maskinporten authority's well-known metadata names.</summary>
        internal const string MaskinportenIssuer = "altinn.maskinporten.issuer";

        /// <summary>The issuer that the Maskinporten authority's well-known metadata named before it changed.</summary>
        internal const string MaskinportenPreviousIssuer = "altinn.maskinporten.previous_issuer";

        /// <summary>The number of signees of a signing task.</summary>
        internal const string SigningSigneesCount = "altinn.signing.signees.count";

        /// <summary>The party IDs of the signees of a signing task.</summary>
        internal const string SigningSigneesPartyIds = "altinn.signing.signees.party_ids";

        /// <summary>The number of sign documents, the signatures stored on an instance.</summary>
        internal const string SigningSignDocumentsCount = "altinn.signing.sign_documents.count";

        /// <summary>The data element GUIDs of sign documents.</summary>
        internal const string SigningSignDocumentsDataGuids = "altinn.signing.sign_documents.data_guids";

        /// <summary>The ID that a payment processor gave a payment.</summary>
        internal const string PaymentId = "altinn.payment.id";

        /// <summary>The ID of the payment processor that handles a payment.</summary>
        internal const string PaymentProcessorId = "altinn.payment.processor.id";

        /// <summary>The status of a payment, such as <c>Paid</c> or <c>Skipped</c>.</summary>
        internal const string PaymentStatus = "altinn.payment.status";

        /// <summary>The ID of a shipment, one sending of a notification order.</summary>
        internal const string NotificationShipmentId = "altinn.notification.shipment.id";

        /// <summary>The number of reminders a notification order has.</summary>
        internal const string NotificationRemindersCount = "altinn.notification.reminders.count";

        /// <summary>The shipment IDs of the reminders of a notification order.</summary>
        internal const string NotificationRemindersShipmentIds = "altinn.notification.reminders.shipment_ids";

        /// <summary>The ID of an option list, as the app's layouts and options name it.</summary>
        internal const string OptionsId = "altinn.options.id";

        /// <summary>The ID of an external API the app has registered.</summary>
        internal const string ExternalApiId = "altinn.external_api.id";

        /// <summary>The full name of the .NET type of a data processor the app implements.</summary>
        internal const string DataProcessorType = "altinn.data.processor.type";

        /// <summary>The path of a field in a data model, such as <c>skjema.rader[2].belop</c>.</summary>
        internal const string DataField = "altinn.data.field";

        /// <summary>The index of a row in a list in a data model.</summary>
        internal const string DataRowIndex = "altinn.data.row.index";

        /// <summary>The <c>altinnRowId</c> of a row in a list in a data model.</summary>
        internal const string DataRowId = "altinn.data.row.id";

        /// <summary>The field in a data model that a calculation sets, with its row indices.</summary>
        internal const string CalculationField = "altinn.calculation.field";

        /// <summary>The JSON kind of a value a calculation gave, such as <c>String</c> or <c>Array</c>.</summary>
        internal const string CalculationValueKind = "altinn.calculation.value_kind";

        /// <summary>The name of a definition in an app's expression validation configuration.</summary>
        internal const string ValidationDefinitionName = "altinn.validation.definition.name";

        /// <summary>The name of the definition that an expression validation refers to.</summary>
        internal const string ValidationDefinitionRef = "altinn.validation.definition.ref";
    }
}
