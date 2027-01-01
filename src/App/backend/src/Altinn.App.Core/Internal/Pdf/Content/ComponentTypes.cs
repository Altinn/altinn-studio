using System.Collections.Frozen;
using static Altinn.App.Core.Internal.Pdf.Content.ComponentKind;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>What the components of a type are, which decides where they are printed.</summary>
internal enum ComponentKind
{
    /// <summary>The user answers in it, or it shows what they have answered.</summary>
    Asked,

    /// <summary>It shows a value that the layout gives it.</summary>
    Given,

    /// <summary>Texts, tables and what other components are in.</summary>
    Other,

    /// <summary>Only a layout has it, since a summary has no counterpart for it.</summary>
    LayoutOnly,

    /// <summary>It is only for the user to press.</summary>
    Control,
}

/// <param name="Name">The type, written as in the layouts' schema.</param>
/// <param name="Kind">What its components are.</param>
/// <param name="Settings">What a PDF reads from them, besides what every component can have.</param>
internal sealed record ComponentType(string Name, ComponentKind Kind, params IReadOnlyList<Type> Settings)
{
    /// <summary>Whether it has something to put in a field or a table cell.</summary>
    public bool HasAnswer => Kind is Asked or Given;
}

/// <summary>Every type of component.</summary>
internal static class ComponentTypes
{
    private static readonly FrozenDictionary<string, ComponentType> _all = new ComponentType[]
    {
        new("Accordion", Other, typeof(GroupSettings)),
        new("AccordionGroup", Other),
        new("ActionButton", Control),
        new("Address", Asked, typeof(AddressSettings)),
        new("Alert", Other, typeof(NoticeSettings)),
        new("AttachmentList", Other, typeof(AttachmentListSettings)),
        new("Audio", Other),
        new("BrokerFileTransfer", Asked),
        new("Button", Control),
        new("ButtonGroup", Control),
        new("Cards", Other, typeof(PartsSettings)),
        new("Checkboxes", Asked, typeof(OptionsSettings)),
        new("Custom", Asked),
        new("CustomButton", Control),
        new("Date", Given, typeof(ValueSettings), typeof(DateSettings)),
        new("Datepicker", Asked, typeof(DateSettings)),
        new("Divider", Other),
        new("Dropdown", Asked, typeof(OptionsSettings)),
        new("FileUpload", Asked, typeof(OptionsSettings)),
        new("Grid", Other, typeof(GridSettings)),
        new("Group", Other, typeof(GroupSettings)),
        new("Heading", Other, typeof(HeadingSettings)),
        new("IFrame", Other),
        new("Image", Other, typeof(ImageSettings)),
        new("ImageUpload", Asked),
        new("Input", Asked, typeof(NumberSettings)),
        new("InstanceInformation", Other, typeof(InstanceInformationSettings)),
        new("InstantiationButton", Control),
        new("Likert", Other, typeof(LikertSettings), typeof(OptionsSettings)),
        new("LikertItem", Asked, typeof(OptionsSettings)),
        new("Link", LayoutOnly),
        new("List", Asked, typeof(ListSettings)),
        new("Map", Asked, typeof(MapSettings)),
        new("MultipleSelect", Asked, typeof(OptionsSettings)),
        new("NavigationBar", Control),
        new("NavigationButtons", Control),
        new("Number", Given, typeof(ValueSettings), typeof(NumberSettings)),
        new("Option", Given, typeof(ValueSettings), typeof(OptionsSettings)),
        new("OrganizationLookup", Asked),
        new("Panel", Other, typeof(NoticeSettings)),
        new("Paragraph", Other),
        new("Payment", Other),
        new("PaymentDetails", Other),
        new("PDFPreviewButton", Control),
        new("PersonLookup", Asked),
        new("PrintButton", Control),
        new("RadioButtons", Asked, typeof(OptionsSettings)),
        new("RepeatingGroup", Other, typeof(RepeatingGroupSettings)),
        new("SigneeList", Other),
        new("SigningActions", Control),
        new("SigningDocumentList", Other),
        new("Subform", Asked, typeof(SubformSettings)),
        new("Summary", LayoutOnly, typeof(LegacySummarySettings)),
        new("Summary2", LayoutOnly, typeof(SummarySettings)),
        new("Tabs", Other, typeof(PartsSettings)),
        new("Text", Given, typeof(ValueSettings)),
        new("TextArea", Asked),
        new("TimePicker", Asked),
        new("Video", Other),
    }.ToFrozenDictionary(type => type.Name, StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<ComponentType> All => _all.Values;

    /// <summary>The type with the name, or one that nothing is known about, which stops the PDF where it is printed.</summary>
    public static ComponentType Get(string name) => _all.GetValueOrDefault(name) ?? new ComponentType(name, Other);
}
