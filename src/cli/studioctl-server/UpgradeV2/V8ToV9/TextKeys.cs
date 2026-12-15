namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>The built-in texts whose key is another in v9. An app overrides a built-in text by giving its key a text.</summary>
internal static class TextKeys
{
    /// <summary>From the key v8 looks a text up by to the key v9 does.</summary>
    public static readonly IReadOnlyList<(string V8, string V9)> Renamed =
    [
        // The app frontend corrected the spelling of the datepicker validation keys.
        ("date_picker.min_date_exeeded", "date_picker.min_date_exceeded"),
        ("date_picker.max_date_exeeded", "date_picker.max_date_exceeded"),
        // A built-in backend validation issue had its issue code as its message, so the code was the key to override.
        // It has a text key of its own in v9.
        ("MissingContentType", "validation_errors.missing_content_type"),
        ("DataElementTooLarge", "validation_errors.file_too_large"),
        ("DataElementFileInfected", "validation_errors.file_infected"),
        ("DataElementFileScanPending", "validation_errors.file_scan_pending"),
        ("TooManyDataElementsOfType", "validation_errors.too_many_data_elements"),
        ("TooFewDataElementsOfType", "validation_errors.too_few_data_elements"),
        // The built-in validation texts are under validation_errors, with those of the frontend, and the built-in
        // PDF texts under pdf.
        ("backend.validation_errors.required", "validation_errors.required"),
        ("backend.xsd_validation", "validation_errors.xsd"),
        ("altinn.standard_validation.file_content_type_not_allowed", "validation_errors.file_content_type_not_allowed"),
        ("backend.pdf_default_file_name", "pdf.default_file_name"),
        ("pdfPreviewText", "pdf.preview_text"),
    ];

    /// <summary>
    /// The text shown beside a required field. v8 showed an asterisk, and apps gave this key a text to say it in
    /// words. v9 says it in words itself.
    /// </summary>
    public const string RequiredLabel = "form_filler.required_label";
}
