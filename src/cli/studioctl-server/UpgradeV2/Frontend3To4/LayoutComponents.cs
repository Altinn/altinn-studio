using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal static class LayoutComponents
{
    public static Evidence At(OpenFile<FormsLayoutDocument> page, Frontend3LayoutComponent component) =>
        new(page.Path, component.Entry.Range.Start.Line, component.Id);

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
