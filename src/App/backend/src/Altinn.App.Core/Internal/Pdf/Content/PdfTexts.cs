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
