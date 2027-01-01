# Built-in texts

An app changes one of these texts by adding a text resource with the same key.

## `validation_errors.missing_content_type`

| Language | Default text |
|---|---|
| nb | Filen har ingen filtype. |
| nn | Fila har ingen filtype. |
| en | The file is missing a content type. |

| Variable | Source | Description |
|---|---|---|
| `filename` | `customTextParameters` | Name of the file. Empty if the name is unknown. |
| `dataType` | `customTextParameters` | Id of the data type. |

## `validation_errors.file_content_type_not_allowed`

| Language | Default text |
|---|---|
| nb | Det ser ut som du prøver å laste opp en filtype som ikke er tillatt. Sjekk at filen faktisk er av den typen den utgir seg for å være. Tillatte filtyper er: {allowedContentTypes}. |
| nn | Det ser ut som du prøver å lasta opp ein filtype som ikkje er tillaten. Sjekk at fila faktisk er av den typen han gir seg ut for å vera. Tillatne filtypar er: {allowedContentTypes}. |
| en | It looks like you are trying to upload a file type that is not allowed. Please make sure that the file is actually the type it claims to be. Allowed file types are: {allowedContentTypes}. |

| Variable | Source | Description |
|---|---|---|
| `filename` | `customTextParameters` | Name of the file. Empty if the name is unknown. |
| `dataType` | `customTextParameters` | Id of the data type. |
| `contentType` | `customTextParameters` | Content type of the file, without parameters like charset. |
| `allowedContentTypes` | `customTextParameters` | The allowed content types, separated by commas. |

## `validation_errors.file_too_large`

| Language | Default text |
|---|---|
| nb | Filen er for stor. Største tillatte filstørrelse er {maxSize} MB. |
| nn | Fila er for stor. Største tillatne filstorleik er {maxSize} MB. |
| en | The file is too large. The maximum file size is {maxSize} MB. |

| Variable | Source | Description |
|---|---|---|
| `filename` | `customTextParameters` | Name of the file. Empty if the name is unknown. |
| `dataType` | `customTextParameters` | Id of the data type. |
| `maxSize` | `customTextParameters` | Largest allowed file size in MB. |

## `validation_errors.file_infected`

| Language | Default text |
|---|---|
| nb | Filen er infisert med skadelig programvare og kan ikke brukes. |
| nn | Fila er infisert med skadeleg programvare og kan ikkje brukast. |
| en | The file is infected with malware and cannot be used. |

| Variable | Source | Description |
|---|---|---|
| `filename` | `customTextParameters` | Name of the file. Empty if the name is unknown. |
| `dataType` | `customTextParameters` | Id of the data type. |

## `validation_errors.file_scan_pending`

| Language | Default text |
|---|---|
| nb | Filen blir skannet for skadelig programvare. Vent til skanningen er ferdig. |
| nn | Fila blir skanna for skadeleg programvare. Vent til skanninga er ferdig. |
| en | The file is being scanned for malware. Please wait until the scan is complete. |

| Variable | Source | Description |
|---|---|---|
| `filename` | `customTextParameters` | Name of the file. Empty if the name is unknown. |
| `dataType` | `customTextParameters` | Id of the data type. |

## `validation_errors.too_many_data_elements`

| Language | Default text |
|---|---|
| nb | Det er lagt til flere enn {maxCount} elementer av typen {dataType}. |
| nn | Det er lagt til fleire enn {maxCount} element av typen {dataType}. |
| en | More than {maxCount} items of type {dataType} have been added. |

| Variable | Source | Description |
|---|---|---|
| `maxCount` | `customTextParameters` | Largest allowed number of data elements. |
| `dataType` | `customTextParameters` | Id of the data type. |

## `validation_errors.too_few_data_elements`

| Language | Default text |
|---|---|
| nb | Det må legges til minst {minCount} elementer av typen {dataType}. |
| nn | Det må leggjast til minst {minCount} element av typen {dataType}. |
| en | At least {minCount} items of type {dataType} must be added. |

| Variable | Source | Description |
|---|---|---|
| `minCount` | `customTextParameters` | Smallest allowed number of data elements. |
| `dataType` | `customTextParameters` | Id of the data type. |

## `validation_errors.missing_signatures`

| Language | Default text |
|---|---|
| nb | Det mangler påkrevde signaturer. |
| nn | Det manglar påkravde signaturar. |
| en | Required signatures are missing. |

| Variable | Source | Description |
|---|---|---|
| `signedCount` | `customTextParameters` | Number of signees who have signed. |
| `signeeCount` | `customTextParameters` | Number of signees for the task. |
| `minCount` | `customTextParameters` | Smallest number of signatures the signature data type requires. |
| `dataType` | `customTextParameters` | Id of the signature data type. |

## `validation_errors.invalid_signature_hash`

| Language | Default text |
|---|---|
| nb | Signerte data er endret etter at signaturen ble utført. |
| nn | Signerte data er endra etter at signaturen vart utført. |
| en | The signed data has been modified after the signature was made. |

| Variable | Source | Description |
|---|---|---|
| `dataElementId` | `customTextParameters` | Id of the signed data element that has changed. |
| `filename` | `customTextParameters` | Name of the file. Empty if the name is unknown. |
| `dataType` | `customTextParameters` | Id of the data type. |

## `validation_errors.payment_not_completed`

| Language | Default text |
|---|---|
| nb | Betalingen er ikke fullført. |
| nn | Betalinga er ikkje fullført. |
| en | The payment is not complete. |

## `validation_errors.required`

| Language | Default text |
|---|---|
| nb | Feltet er påkrevd |
| nn | Feltet er påkravd |
| en | Field is required |

| Variable | Source | Description |
|---|---|---|
| `field` | `customTextParameters` | Path of the field in the data model. |
| `layoutId` | `customTextParameters` | Id of the layout set. |
| `pageId` | `customTextParameters` | Id of the page. |
| `componentId` | `customTextParameters` | Id of the component. |
| `bindingName` | `customTextParameters` | Name of the data model binding, like simpleBinding. |
| `pageName` | `customTextParameters` | The page id translated as a text resource. |
| `componentTitle` | `customTextParameters` | The component's title. Only set when the title is a text, not an expression. |

## `validation_errors.xsd`

| Language | Default text |
|---|---|
| nb | Feltet {path} bryter reglene satt av XSD. Melding: {message} |
| nn | Feltet {path} bryt reglane sette av XSD. Melding: {message} |
| en | The field {path} is in violation of the rules set by the XSD schema. Message: {message} |

| Variable | Source | Description |
|---|---|---|
| `schema` | `customTextParameters` | Id of the data type whose schema was violated. |
| `message` | `customTextParameters` | The message from the XML schema validation. |
| `path` | `customTextParameters` | XML path of the invalid field, such as /Skjema/melding/gruppe[2]/felt. / when the field is unknown, such as for malformed XML. |

## `pdf.preview_text`

| Language | Default text |
|---|---|
| nb | Dokumentet er en forhåndsvisning |
| nn | Dokumentet er ein førehandsvisning |
| en | The document is a preview |

## `pdf.default_file_name`

| Language | Default text |
|---|---|
| all | {appName}.pdf |

| Variable | Source | Description |
|---|---|---|
| `appName` | `text`: `appName`, or "Altinn PDF" when it has no value | The app's name, from the appName text. |

## `pdf.choice_selected`

| Language | Default text |
|---|---|
| nb | Valgt |
| nn | Vald |
| en | Selected |

## `pdf.choice_not_selected`

| Language | Default text |
|---|---|
| nb | Ikke valgt |
| nn | Ikkje vald |
| en | Not selected |

## `general.empty_summary`

| Language | Default text |
|---|---|
| nb | Du har ikke lagt inn informasjon her |
| nn | Du har ikkje lagt inn informasjon her |
| en | You have not entered any information here |

## `receipt.date_sent`

| Language | Default text |
|---|---|
| nb | Dato sendt |
| nn | Dato sendt |
| en | Date sent |

## `receipt.sender`

| Language | Default text |
|---|---|
| nb | Avsender |
| nn | Avsendar |
| en | Sender |

## `receipt.receiver`

| Language | Default text |
|---|---|
| nb | Mottaker |
| nn | Mottakar |
| en | Receiver |

## `receipt.ref_num`

| Language | Default text |
|---|---|
| nb | Referansenummer |
| nn | Referansenummer |
| en | Reference number |

## `address_component.address`

| Language | Default text |
|---|---|
| nb | Gateadresse |
| nn | Gateadresse |
| en | Street Address |

## `address_component.zip_code`

| Language | Default text |
|---|---|
| nb | Postnr |
| nn | Postnr |
| en | Zip Code |

## `address_component.post_place`

| Language | Default text |
|---|---|
| nb | Poststed |
| nn | Poststad |
| en | Post Place |

## `address_component.care_of`

| Language | Default text |
|---|---|
| nb | C/O eller annen tilleggsadresse |
| nn | C/O eller annan tilleggsadresse |
| en | C/O or other additional address |

## `address_component.house_number`

| Language | Default text |
|---|---|
| nb | Bolignummer |
| nn | Bustadnummer |
| en | House Number |

## `person_lookup.ssn_label`

| Language | Default text |
|---|---|
| nb | Fødselsnummer |
| nn | Fødselsnummer |
| en | National ID number/D-number |

## `person_lookup.name_label`

| Language | Default text |
|---|---|
| nb | Navn |
| nn | Namn |
| en | Name |

## `organization_lookup.orgnr_label`

| Language | Default text |
|---|---|
| nb | Organisasjonsnummer |
| nn | Organisasjonsnummer |
| en | Organisation number |

## `organization_lookup.org_name`

| Language | Default text |
|---|---|
| nb | Organisasjonsnavn |
| nn | Organisasjonsnamn |
| en | Organisation name |

## `map_component.selectedLocation`

| Language | Default text |
|---|---|
| nb | Valgt lokasjon: {0}° nord, {1}° øst |
| nn | Valt lokasjon: {0}° nord, {1}° øst |
| en | Selected location: {0}° north, {1}° east |

| Variable | Source | Description |
|---|---|---|
| `0` | `customTextParameters` | The latitude. |
| `1` | `customTextParameters` | The longitude. |

## `image_upload_component.summary_empty`

| Language | Default text |
|---|---|
| nb | Du har ikke lastet opp noe bilde |
| nn | Du har ikkje lasta opp noko bilde |
| en | You haven't uploaded an image |

## `form_filler.file_uploader_list_header_name`

| Language | Default text |
|---|---|
| nb | Navn |
| nn | Namn |
| en | Name |

## `form_filler.file_uploader_list_header_file_size`

| Language | Default text |
|---|---|
| nb | Filstørrelse |
| nn | Filstorleik |
| en | File size |

## `broker_file_transfer.sent`

| Language | Default text |
|---|---|
| nb | Sendt |
| nn | Sendt |
| en | Sent |

## `broker_file_transfer.checking`

| Language | Default text |
|---|---|
| nb | Kontrolleres |
| nn | Blir kontrollert |
| en | Being checked |

## `broker_file_transfer.rejected`

| Language | Default text |
|---|---|
| nb | Avvist |
| nn | Avvist |
| en | Rejected |

## `broker_file_transfer.not_fully_sent`

| Language | Default text |
|---|---|
| nb | Ikke ferdig sendt |
| nn | Ikkje ferdig sendt |
| en | Not fully sent |

## `broker_file_transfer.file_transfer_id`

| Language | Default text |
|---|---|
| nb | Formidlings-ID: {0} |
| nn | Formidlings-ID: {0} |
| en | File transfer ID: {0} |

| Variable | Source | Description |
|---|---|---|
| `0` | `customTextParameters` | The ID in Altinn Broker. |

## `broker_file_transfer.sent_file`

| Language | Default text |
|---|---|
| nb | Filen er sendt |
| nn | Fila er sendt |
| en | File sent |

## `broker_file_transfer.unsent_file`

| Language | Default text |
|---|---|
| nb | Filen som sendes |
| nn | Fila som blir sendt |
| en | File being sent |

## `payment.receipt.title`

| Language | Default text |
|---|---|
| nb | Betalingskvittering |
| nn | Betalingskvittering |
| en | Payment receipt |

## `payment.receipt.payment_id`

| Language | Default text |
|---|---|
| nb | Betalings-ID |
| nn | Betalings-ID |
| en | Payment ID |

## `payment.receipt.altinn_ref`

| Language | Default text |
|---|---|
| nb | Altinn reference |
| nn | Altinn referanse |
| en | Altinn reference |

## `payment.receipt.payment_date`

| Language | Default text |
|---|---|
| nb | Dato for kjøp |
| nn | Dato for kjøp |
| en | Date of purchase |

## `payment.receipt.total_amount`

| Language | Default text |
|---|---|
| nb | Total beløp |
| nn | Total beløp |
| en | Total amount |

## `payment.receipt.receiver`

| Language | Default text |
|---|---|
| nb | Mottaker |
| nn | Mottakar |
| en | Receiver |

## `payment.receipt.payer`

| Language | Default text |
|---|---|
| nb | Betaler |
| nn | Betaler |
| en | Payer |

## `payment.receipt.name`

| Language | Default text |
|---|---|
| nb | Navn |
| nn | Namn |
| en | Name |

## `payment.receipt.phone`

| Language | Default text |
|---|---|
| nb | Telefon |
| nn | Telefon |
| en | Phone |

## `payment.receipt.company_name`

| Language | Default text |
|---|---|
| nb | Firmanavn |
| nn | Firmanamn |
| en | Company name |

## `payment.receipt.org_number`

| Language | Default text |
|---|---|
| nb | Organisasjonsnummer |
| nn | Organisasjonsnummer |
| en | Organisation number |

## `payment.receipt.contact_person`

| Language | Default text |
|---|---|
| nb | Kontaktperson |
| nn | Kontaktperson |
| en | Contact person |

## `payment.receipt.contact_phone`

| Language | Default text |
|---|---|
| nb | Kontakttelefon |
| nn | Kontakttelefon |
| en | Contact phone |

## `payment.receipt.contact_email`

| Language | Default text |
|---|---|
| nb | Kontakt-e-post |
| nn | Kontakt-e-post |
| en | Contact email |

## `payment.receipt.address`

| Language | Default text |
|---|---|
| nb | Adresse |
| nn | Adresse |
| en | Address |

## `payment.receipt.org_num`

| Language | Default text |
|---|---|
| nb | Organisasjonsnummer |
| nn | Organisasjonsnummer |
| en | Org number |

## `payment.receipt.account_number`

| Language | Default text |
|---|---|
| nb | Kontonummer |
| nn | Kontonummer |
| en | Account number |

## `payment.receipt.card_number`

| Language | Default text |
|---|---|
| nb | Kortnummer |
| nn | Kortnummer |
| en | Card number |

## `payment.receipt.card_expiry`

| Language | Default text |
|---|---|
| nb | Utløpsdato |
| nn | Utløpsdato |
| en | Card expiry |

## `payment.receipt.email`

| Language | Default text |
|---|---|
| nb | E-post |
| nn | E-post |
| en | Email |

## `payment.component.description`

| Language | Default text |
|---|---|
| nb | Beskrivelse |
| nn | Skildring |
| en | Description |

## `payment.component.quantity`

| Language | Default text |
|---|---|
| nb | Antall |
| nn | Tal |
| en | Quantity |

## `payment.component.price`

| Language | Default text |
|---|---|
| nb | Pris |
| nn | Pris |
| en | Price |

## `payment.component.total`

| Language | Default text |
|---|---|
| nb | Totalt |
| nn | Totalt |
| en | Total |

## `payment.component.vat`

| Language | Default text |
|---|---|
| nb | MVA |
| nn | MVA |
| en | VAT |

## `signee_list.header_name`

| Language | Default text |
|---|---|
| nb | Navn |
| nn | Namn |
| en | Name |

## `signee_list.header_on_behalf_of`

| Language | Default text |
|---|---|
| nb | På vegne av |
| nn | På vegne av |
| en | On behalf of |

## `signee_list.header_status`

| Language | Default text |
|---|---|
| all | Status |

## `signee_list.signee_status_signed`

| Language | Default text |
|---|---|
| nb | Signert |
| nn | Signert |
| en | Signed |

## `signee_list.signee_status_waiting`

| Language | Default text |
|---|---|
| nb | Venter på signering |
| nn | Ventar på signering |
| en | Waiting for signing |

## `signee_list.signee_status_delegation_failed`

| Language | Default text |
|---|---|
| nb | Delegering mislyktes |
| nn | Delegering mislukkast |
| en | Delegation failed |

## `signee_list.signee_status_notification_failed`

| Language | Default text |
|---|---|
| nb | Varsling mislyktes |
| nn | Varsling mislukkast |
| en | Notification failed |

## `signee_list_summary.name_placeholder`

| Language | Default text |
|---|---|
| nb | Ukjent navn |
| nn | Ukjent namn |
| en | Unknown name |

## `signee_list_summary.on_behalf_of`

| Language | Default text |
|---|---|
| nb | på vegne av |
| nn | på vegne av |
| en | on behalf of |

## `signee_list_summary.no_signatures`

| Language | Default text |
|---|---|
| nb | Ingen signaturer funnet. |
| nn | Ingen signaturar. |
| en | No signatures found. |

## `signee_list.no_signees`

| Language | Default text |
|---|---|
| nb | Ingen signatarer funnet. |
| nn | Ingen signatarar funne. |
| en | No signees found. |

## `signee_list_summary.signed_time`

| Language | Default text |
|---|---|
| nb | Digitalt signert gjennom Altinn {0} |
| nn | Digitalt signert gjennom Altinn {0} |
| en | Digitally signed through Altinn {0} |

| Variable | Source | Description |
|---|---|---|
| `0` | `customTextParameters` | When the document was signed. |

## `signing_document_list.header_filename`

| Language | Default text |
|---|---|
| nb | Navn |
| nn | Namn |
| en | Name |

## `signing_document_list.header_attachment_type`

| Language | Default text |
|---|---|
| nb | Vedleggstype |
| nn | Vedleggstype |
| en | Attachment type |

## `signing_document_list.header_size`

| Language | Default text |
|---|---|
| nb | Størrelse |
| nn | Storleik |
| en | Size |

## `signing_document_list.attachment_type_form`

| Language | Default text |
|---|---|
| nb | Skjema |
| nn | Skjema |
| en | Form |

## `signing_document_list_summary.header`

| Language | Default text |
|---|---|
| nb | Signerte dokumenter |
| nn | Signerte dokument |
| en | Signed documents |

## `general.empty_table`

| Language | Default text |
|---|---|
| nb | Ingen data funnet. |
| nn | Ingen data funne. |
| en | No data found. |

## `group.validation_severity_warning`

| Language | Default text |
|---|---|
| nb | Advarsel |
| nn | Åtvaring |
| en | Warning |

## `group.validation_severity_error`

| Language | Default text |
|---|---|
| nb | Feil |
| nn | Feil |
| en | Error |

## `group.validation_severity_success`

| Language | Default text |
|---|---|
| nb | Suksess |
| nn | Suksess |
| en | Success |
