namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal static class LayoutComponents
{
    public static bool IsFormField(string type) =>
        type
            is "Address"
                or "Checkboxes"
                or "Custom"
                or "Datepicker"
                or "Dropdown"
                or "FileUpload"
                or "FileUploadWithTag"
                or "Grid"
                or "Input"
                or "Likert"
                or "List"
                or "Map"
                or "MultipleSelect"
                or "RadioButtons"
                or "TextArea";
}
