using Altinn.App.Core.Internal.Texts;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// The texts that PDFs have of their own. They are the frontend's texts with the same keys, so that an app that has
/// changed one of them changes it here too.
/// </summary>
internal static class PdfTexts
{
    // Before the texts, which add themselves to it
    private static readonly List<BackendTextResource> _all = [];

    public static IReadOnlyList<BackendTextResource> All => _all;

    public static readonly BackendTextResource NoAnswer = Add(
        "general.empty_summary",
        "Du har ikke lagt inn informasjon her",
        "Du har ikkje lagt inn informasjon her",
        "You have not entered any information here"
    );

    public static readonly BackendTextResource DateSent = Add(
        "receipt.date_sent",
        "Dato sendt",
        "Dato sendt",
        "Date sent"
    );

    public static readonly BackendTextResource Sender = Add("receipt.sender", "Avsender", "Avsendar", "Sender");

    public static readonly BackendTextResource Receiver = Add("receipt.receiver", "Mottaker", "Mottakar", "Receiver");

    public static readonly BackendTextResource ReferenceNumber = Add(
        "receipt.ref_num",
        "Referansenummer",
        "Referansenummer",
        "Reference number"
    );

    public static readonly BackendTextResource Address = Add(
        "address_component.address",
        "Gateadresse",
        "Gateadresse",
        "Street Address"
    );

    public static readonly BackendTextResource ZipCode = Add(
        "address_component.zip_code",
        "Postnr",
        "Postnr",
        "Zip Code"
    );

    public static readonly BackendTextResource PostPlace = Add(
        "address_component.post_place",
        "Poststed",
        "Poststad",
        "Post Place"
    );

    public static readonly BackendTextResource CareOf = Add(
        "address_component.care_of",
        "C/O eller annen tilleggsadresse",
        "C/O eller annan tilleggsadresse",
        "C/O or other additional address"
    );

    public static readonly BackendTextResource HouseNumber = Add(
        "address_component.house_number",
        "Bolignummer",
        "Bustadnummer",
        "House Number"
    );

    public static readonly BackendTextResource PersonNumber = Add(
        "person_lookup.ssn_label",
        "Fødselsnummer",
        "Fødselsnummer",
        "National ID number/D-number"
    );

    public static readonly BackendTextResource PersonName = Add("person_lookup.name_label", "Navn", "Namn", "Name");

    public static readonly BackendTextResource OrganizationNumber = Add(
        "organization_lookup.orgnr_label",
        "Organisasjonsnummer",
        "Organisasjonsnummer",
        "Organisation number"
    );

    public static readonly BackendTextResource OrganizationName = Add(
        "organization_lookup.org_name",
        "Organisasjonsnavn",
        "Organisasjonsnamn",
        "Organisation name"
    );

    public static readonly BackendTextResource SelectedLocation = Add(
        "map_component.selectedLocation",
        "Valgt lokasjon: {0}° nord, {1}° øst",
        "Valt lokasjon: {0}° nord, {1}° øst",
        "Selected location: {0}° north, {1}° east",
        BackendTextVariable.CustomTextParameter("0", "The latitude."),
        BackendTextVariable.CustomTextParameter("1", "The longitude.")
    );

    public static readonly BackendTextResource NoImage = Add(
        "image_upload_component.summary_empty",
        "Du har ikke lastet opp noe bilde",
        "Du har ikkje lasta opp noko bilde",
        "You haven't uploaded an image"
    );

    public static readonly BackendTextResource FileName = Add(
        "form_filler.file_uploader_list_header_name",
        "Navn",
        "Namn",
        "Name"
    );

    public static readonly BackendTextResource FileSize = Add(
        "form_filler.file_uploader_list_header_file_size",
        "Filstørrelse",
        "Filstorleik",
        "File size"
    );

    public static readonly BackendTextResource FileTransferSent = Add(
        "broker_file_transfer.sent",
        "Sendt",
        "Sendt",
        "Sent"
    );

    public static readonly BackendTextResource FileTransferChecking = Add(
        "broker_file_transfer.checking",
        "Kontrolleres",
        "Blir kontrollert",
        "Being checked"
    );

    public static readonly BackendTextResource FileTransferRejected = Add(
        "broker_file_transfer.rejected",
        "Avvist",
        "Avvist",
        "Rejected"
    );

    public static readonly BackendTextResource FileTransferNotFullySent = Add(
        "broker_file_transfer.not_fully_sent",
        "Ikke ferdig sendt",
        "Ikkje ferdig sendt",
        "Not fully sent"
    );

    public static readonly BackendTextResource FileTransferId = Add(
        "broker_file_transfer.file_transfer_id",
        "Formidlings-ID: {0}",
        "Formidlings-ID: {0}",
        "File transfer ID: {0}",
        BackendTextVariable.CustomTextParameter("0", "The ID in Altinn Broker.")
    );

    public static readonly BackendTextResource SentFile = Add(
        "broker_file_transfer.sent_file",
        "Filen er sendt",
        "Fila er sendt",
        "File sent"
    );

    public static readonly BackendTextResource UnsentFile = Add(
        "broker_file_transfer.unsent_file",
        "Filen som sendes",
        "Fila som blir sendt",
        "File being sent"
    );

    public static readonly BackendTextResource PaymentReceipt = Add(
        "payment.receipt.title",
        "Betalingskvittering",
        "Betalingskvittering",
        "Payment receipt"
    );

    public static readonly BackendTextResource PaymentId = Add(
        "payment.receipt.payment_id",
        "Betalings-ID",
        "Betalings-ID",
        "Payment ID"
    );

    public static readonly BackendTextResource PaymentReference = Add(
        "payment.receipt.altinn_ref",
        "Altinn reference",
        "Altinn referanse",
        "Altinn reference"
    );

    public static readonly BackendTextResource PaymentDate = Add(
        "payment.receipt.payment_date",
        "Dato for kjøp",
        "Dato for kjøp",
        "Date of purchase"
    );

    public static readonly BackendTextResource PaymentTotalAmount = Add(
        "payment.receipt.total_amount",
        "Total beløp",
        "Total beløp",
        "Total amount"
    );

    public static readonly BackendTextResource PaymentReceiver = Add(
        "payment.receipt.receiver",
        "Mottaker",
        "Mottakar",
        "Receiver"
    );

    public static readonly BackendTextResource PaymentPayer = Add(
        "payment.receipt.payer",
        "Betaler",
        "Betaler",
        "Payer"
    );

    public static readonly BackendTextResource PaymentName = Add("payment.receipt.name", "Navn", "Namn", "Name");

    public static readonly BackendTextResource PaymentPhone = Add(
        "payment.receipt.phone",
        "Telefon",
        "Telefon",
        "Phone"
    );

    public static readonly BackendTextResource PaymentCompanyName = Add(
        "payment.receipt.company_name",
        "Firmanavn",
        "Firmanamn",
        "Company name"
    );

    public static readonly BackendTextResource PaymentPayerOrganizationNumber = Add(
        "payment.receipt.org_number",
        "Organisasjonsnummer",
        "Organisasjonsnummer",
        "Organisation number"
    );

    public static readonly BackendTextResource PaymentContactPerson = Add(
        "payment.receipt.contact_person",
        "Kontaktperson",
        "Kontaktperson",
        "Contact person"
    );

    public static readonly BackendTextResource PaymentContactPhone = Add(
        "payment.receipt.contact_phone",
        "Kontakttelefon",
        "Kontakttelefon",
        "Contact phone"
    );

    public static readonly BackendTextResource PaymentContactEmail = Add(
        "payment.receipt.contact_email",
        "Kontakt-e-post",
        "Kontakt-e-post",
        "Contact email"
    );

    public static readonly BackendTextResource PaymentAddress = Add(
        "payment.receipt.address",
        "Adresse",
        "Adresse",
        "Address"
    );

    public static readonly BackendTextResource PaymentReceiverOrganizationNumber = Add(
        "payment.receipt.org_num",
        "Organisasjonsnummer",
        "Organisasjonsnummer",
        "Org number"
    );

    public static readonly BackendTextResource PaymentAccountNumber = Add(
        "payment.receipt.account_number",
        "Kontonummer",
        "Kontonummer",
        "Account number"
    );

    public static readonly BackendTextResource PaymentCardNumber = Add(
        "payment.receipt.card_number",
        "Kortnummer",
        "Kortnummer",
        "Card number"
    );

    public static readonly BackendTextResource PaymentCardExpiry = Add(
        "payment.receipt.card_expiry",
        "Utløpsdato",
        "Utløpsdato",
        "Card expiry"
    );

    public static readonly BackendTextResource PaymentEmail = Add("payment.receipt.email", "E-post", "E-post", "Email");

    public static readonly BackendTextResource PaymentDescription = Add(
        "payment.component.description",
        "Beskrivelse",
        "Skildring",
        "Description"
    );

    public static readonly BackendTextResource PaymentQuantity = Add(
        "payment.component.quantity",
        "Antall",
        "Tal",
        "Quantity"
    );

    public static readonly BackendTextResource PaymentPrice = Add("payment.component.price", "Pris", "Pris", "Price");

    public static readonly BackendTextResource PaymentTotal = Add(
        "payment.component.total",
        "Totalt",
        "Totalt",
        "Total"
    );

    public static readonly BackendTextResource PaymentVat = Add("payment.component.vat", "MVA", "MVA", "VAT");

    public static readonly BackendTextResource SigneeName = Add("signee_list.header_name", "Navn", "Namn", "Name");

    public static readonly BackendTextResource SigneeOnBehalfOf = Add(
        "signee_list.header_on_behalf_of",
        "På vegne av",
        "På vegne av",
        "On behalf of"
    );

    public static readonly BackendTextResource SigneeStatus = Add(
        "signee_list.header_status",
        "Status",
        "Status",
        "Status"
    );

    public static readonly BackendTextResource SigneeSigned = Add(
        "signee_list.signee_status_signed",
        "Signert",
        "Signert",
        "Signed"
    );

    public static readonly BackendTextResource SigneeWaiting = Add(
        "signee_list.signee_status_waiting",
        "Venter på signering",
        "Ventar på signering",
        "Waiting for signing"
    );

    public static readonly BackendTextResource SigneeDelegationFailed = Add(
        "signee_list.signee_status_delegation_failed",
        "Delegering mislyktes",
        "Delegering mislukkast",
        "Delegation failed"
    );

    public static readonly BackendTextResource SigneeNotificationFailed = Add(
        "signee_list.signee_status_notification_failed",
        "Varsling mislyktes",
        "Varsling mislukkast",
        "Notification failed"
    );

    public static readonly BackendTextResource SigneeUnknownName = Add(
        "signee_list_summary.name_placeholder",
        "Ukjent navn",
        "Ukjent namn",
        "Unknown name"
    );

    public static readonly BackendTextResource SigneeInSummaryOnBehalfOf = Add(
        "signee_list_summary.on_behalf_of",
        "på vegne av",
        "på vegne av",
        "on behalf of"
    );

    public static readonly BackendTextResource NoSignatures = Add(
        "signee_list_summary.no_signatures",
        "Ingen signaturer funnet.",
        "Ingen signaturar.",
        "No signatures found."
    );

    public static readonly BackendTextResource NoSignees = Add(
        "signee_list.no_signees",
        "Ingen signatarer funnet.",
        "Ingen signatarar funne.",
        "No signees found."
    );

    public static readonly BackendTextResource SignedTime = Add(
        "signee_list_summary.signed_time",
        "Digitalt signert gjennom Altinn {0}",
        "Digitalt signert gjennom Altinn {0}",
        "Digitally signed through Altinn {0}",
        BackendTextVariable.CustomTextParameter("0", "When the document was signed.")
    );

    public static readonly BackendTextResource DocumentName = Add(
        "signing_document_list.header_filename",
        "Navn",
        "Namn",
        "Name"
    );

    public static readonly BackendTextResource DocumentType = Add(
        "signing_document_list.header_attachment_type",
        "Vedleggstype",
        "Vedleggstype",
        "Attachment type"
    );

    public static readonly BackendTextResource DocumentSize = Add(
        "signing_document_list.header_size",
        "Størrelse",
        "Storleik",
        "Size"
    );

    public static readonly BackendTextResource DocumentIsForm = Add(
        "signing_document_list.attachment_type_form",
        "Skjema",
        "Skjema",
        "Form"
    );

    public static readonly BackendTextResource SignedDocuments = Add(
        "signing_document_list_summary.header",
        "Signerte dokumenter",
        "Signerte dokument",
        "Signed documents"
    );

    public static readonly BackendTextResource EmptyTable = Add(
        "general.empty_table",
        "Ingen data funnet.",
        "Ingen data funne.",
        "No data found."
    );

    public static readonly BackendTextResource Warning = Add(
        "group.validation_severity_warning",
        "Advarsel",
        "Åtvaring",
        "Warning"
    );

    public static readonly BackendTextResource Error = Add("group.validation_severity_error", "Feil", "Feil", "Error");

    public static readonly BackendTextResource Success = Add(
        "group.validation_severity_success",
        "Suksess",
        "Suksess",
        "Success"
    );

    private static BackendTextResource Add(
        string key,
        string nb,
        string nn,
        string en,
        params BackendTextVariable[] parameters
    )
    {
        var text = new BackendTextResource
        {
            Key = key,
            Texts = new LocalizedText(nb, nn, en),
            Variables = parameters,
        };
        _all.Add(text);
        return text;
    }
}
