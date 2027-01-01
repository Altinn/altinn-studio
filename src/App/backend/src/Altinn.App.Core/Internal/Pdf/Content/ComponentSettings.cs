using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Reads the settings of components. Only those in <see cref="ComponentTypes"/> can be read, so that the check at startup
/// knows about them all.
/// </summary>
internal static class ComponentSettings
{
    private static readonly JsonSerializerOptions _jsonOptions = AppFileJson.CreateSerializerOptions(
        new JsonSerializerOptions(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true }
    );

    /// <param name="component">The component in its layout.</param>
    /// <param name="componentType">The component's type.</param>
    /// <param name="settings">Which kind of its settings to read.</param>
    /// <exception cref="JsonException">When one of them cannot be read.</exception>
    public static object Read(JsonElement component, string componentType, Type settings) =>
        Of(componentType).Contains(settings)
            ? Read(component, settings)
            : throw new UnreachableException($"{settings.Name} is not among the settings of {componentType}.");

    /// <summary>The first mistake in each kind of settings that the component has, with the path to it.</summary>
    public static List<string> FindMistakes(JsonElement component, string componentType)
    {
        List<string> mistakes = [];
        foreach (Type settings in Of(componentType))
        {
            try
            {
                Read(component, settings);
            }
            catch (JsonException exception)
            {
                mistakes.Add(Describe(exception));
            }
        }

        return mistakes;
    }

    /// <summary>What is wrong with the setting that could not be read, after the path to it.</summary>
    public static string Describe(JsonException mistake) =>
        // The rest of .NET's own messages is the path again, and a place in a text that is not the app's file
        $"{mistake.Path}: {mistake.Message.Split(" Path: ")[0]}";

    private static IEnumerable<Type> Of(string componentType) =>
        ComponentTypes.Get(componentType).Settings.Prepend(typeof(CommonSettings));

    private static object Read(JsonElement component, Type settings) =>
        component.Deserialize(settings, _jsonOptions) ?? throw new JsonException("The component is null.");
}

// The component settings that decide what a PDF shows, for the ones the backend's layout model does not have.

/// <summary>Settings any component can have.</summary>
internal sealed record CommonSettings
{
    public GridWidths? Grid { get; init; }

    public PageBreakSettings? PageBreak { get; init; }

    public bool RenderAsSummary { get; init; }

    public Expression? ForceShowInSummary { get; init; }

    /// <summary>How a RepeatingGroup is required, instead of with "required".</summary>
    public int MinCount { get; init; }

    /// <summary>How an upload is required, instead of with "required".</summary>
    public Expression? MinNumberOfAttachments { get; init; }
}

internal sealed record GridWidths
{
    public GridWidth? Xs { get; init; }

    public GridWidth? Sm { get; init; }

    /// <summary>The width of what is in the component, as a part of the component's own.</summary>
    public GridWidths? InnerGrid { get; init; }
}

/// <summary>How many of the columns of a line something covers, or null when the layout says "auto".</summary>
[JsonConverter(typeof(GridWidthConverter))]
internal readonly record struct GridWidth(int? Columns)
{
    /// <summary>The number of columns that a line has.</summary>
    public const int Full = 12;
}

internal sealed class GridWidthConverter : JsonConverter<GridWidth>
{
    public override GridWidth Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.TokenType is JsonTokenType.String ? reader.GetString() : null;
        if (text == "auto")
        {
            return new GridWidth(null);
        }

        // The frontend makes the name of a CSS class from the width, so that "6" is as good as 6
        bool isWhole =
            reader.TokenType is JsonTokenType.Number
                ? reader.TryGetInt32(out int columns)
                : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out columns);
        return isWhole && columns is >= 1 and <= GridWidth.Full
            ? new GridWidth(columns)
            : throw new JsonException($"The width is neither a whole number from 1 to {GridWidth.Full} nor \"auto\".");
    }

    public override void Write(Utf8JsonWriter writer, GridWidth value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Settings are only read.");
}

internal sealed record PageBreakSettings
{
    public Expression? BreakBefore { get; init; }

    public Expression? BreakAfter { get; init; }
}

internal sealed record HeadingSettings(string? Size);

internal sealed record NoticeSettings(string? Severity, string? Variant, JsonElement? ShowIcon)
{
    /// <summary>The app hides the icon for false only, and there are layouts with other values than the two valid ones.</summary>
    public bool HasIcon => ShowIcon is not { ValueKind: JsonValueKind.False };
}

/// <summary>Settings of the components that show a value the layout gives them: Text, Number, Date and Option.</summary>
internal sealed record ValueSettings(Expression? Value, string? Direction);

internal sealed record DateSettings(string? Format);

internal sealed record NumberSettings(NumberFormatting? Formatting);

internal sealed record NumberFormatting
{
    public string? Currency { get; init; }

    public string? Unit { get; init; }

    /// <summary>Where the currency or unit is: "prefix" or "suffix".</summary>
    public string? Position { get; init; }

    public string? Align { get; init; }

    public NumberPattern? Number { get; init; }
}

/// <summary>The settings of the frontend's number format, react-number-format.</summary>
internal sealed record NumberPattern
{
    public Expression? ThousandSeparator { get; init; }

    public Expression? DecimalSeparator { get; init; }

    public Expression? Prefix { get; init; }

    public Expression? Suffix { get; init; }

    public int? DecimalScale { get; init; }

    public bool FixedDecimalScale { get; init; }

    /// <summary>A pattern with a # for each digit.</summary>
    public Expression? Format { get; init; }

    /// <summary>What a # is when there are no more digits.</summary>
    public string? Mask { get; init; }
}

internal sealed record AddressSettings
{
    public bool Simplified { get; init; } = true;
}

internal sealed record LikertSettings
{
    public IReadOnlyList<LikertFilter> Filter { get; init; } = [];

    /// <summary>The questions to show, when several components share a list of questions.</summary>
    public Range GetRows()
    {
        // The setting's first row is number 0, and the row that it stops at is not shown
        return (Get("start") ?? 0)..(Get("stop") ?? ^0);

        Index? Get(string key) => Filter.FirstOrDefault(filter => filter.Key == key) is { } found ? found.Value : null;
    }
}

internal sealed record LikertFilter(string Key)
{
    public required int Value { get; init; }
}

internal sealed record GroupSettings(string? GroupingIndicator, int? HeadingLevel);

/// <summary>The parts of Cards and Tabs, which each show some of the component's children.</summary>
internal sealed record PartsSettings(IReadOnlyList<PartSettings>? Cards, IReadOnlyList<PartSettings>? Tabs);

internal sealed record PartSettings(string? Title, string? Description, IReadOnlyList<string>? Children);

internal sealed record GridSettings(IReadOnlyList<GridRowSettings> Rows);

internal sealed record GridRowSettings
{
    public bool Header { get; init; }

    public bool ReadOnly { get; init; }

    public required IReadOnlyList<GridCellSettings?> Cells { get; init; }
}

internal sealed record GridCellSettings
{
    public string? Text { get; init; }

    public string? Component { get; init; }

    public string? LabelFrom { get; init; }

    public CellStyle? CellStyle { get; init; }

    public string? Width { get; init; }

    public string? AlignText { get; init; }

    /// <summary>In a header row, the settings for the rest of the column too.</summary>
    public ColumnSettings? ColumnOptions { get; init; }
}

internal sealed record CellStyle(Expression? ColSpan);

internal sealed record RepeatingGroupSettings
{
    public IReadOnlyList<string>? TableHeaders { get; init; }

    public IReadOnlyDictionary<string, ColumnSettings>? TableColumns { get; init; }

    public EditSettings? Edit { get; init; }

    public IReadOnlyList<GridRowSettings> RowsBefore { get; init; } = [];

    public IReadOnlyList<GridRowSettings> RowsAfter { get; init; } = [];

    /// <summary>
    /// Whether the user never sees the component in an open row, nor can fill it in the table. The app then hides it
    /// although the component itself is not hidden.
    /// </summary>
    public bool HidesInRows(string componentId) =>
        TableColumns?.GetValueOrDefault(componentId) is { ShowInExpandedEdit: false, EditInTable: not true }
        && Edit?.Mode is not ("onlyTable" or "showAll");

    /// <summary>Whether the user fills in the component in the table, and does not only read it there.</summary>
    public bool IsEditedInTable(string componentId) =>
        TableColumns?.GetValueOrDefault(componentId)?.EditInTable ?? Edit?.Mode == "onlyTable";
}

internal sealed record EditSettings(string? Mode);

internal sealed record ColumnSettings(
    Expression? Hidden,
    string? Width,
    string? AlignText,
    bool? ShowInExpandedEdit,
    bool? EditInTable
);

internal sealed record ListSettings
{
    public string? DataListId { get; init; }

    /// <summary>Whether the list is made for the instance.</summary>
    public bool Secure { get; init; }

    public string? SummaryBinding { get; init; }

    /// <summary>The columns, and the text each has as its heading.</summary>
    public IReadOnlyDictionary<string, string> TableHeaders { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, ColumnSettings>? TableColumns { get; init; }

    public ListPagination? Pagination { get; init; }

    public IReadOnlyDictionary<string, Expression>? QueryParameters { get; init; }
}

internal sealed record ListPagination(int Default);

internal sealed record SubformSettings
{
    /// <summary>The subform's UI folder.</summary>
    public required string LayoutSet { get; init; }

    public IReadOnlyList<SubformColumnSettings> TableColumns { get; init; } = [];

    public Expression? EntryDisplayName { get; init; }
}

internal sealed record SubformColumnSettings(string HeaderContent, SubformCellSettings CellContent);

/// <summary>The value in a cell: a path in the entry's data or an expression, and a text to show when it is empty.</summary>
internal sealed record SubformCellSettings(string? Query, Expression? Value, string? Default);

internal sealed record MapSettings
{
    public IReadOnlyList<MapLayer>? Layers { get; init; }

    public MapCenter? CenterLocation { get; init; }

    public int? Zoom { get; init; }

    /// <summary>The format that shapes are stored in: "WKT", or GeoJSON.</summary>
    public string? GeometryType { get; init; }
}

internal sealed record MapCenter(Expression? Latitude, Expression? Longitude);

/// <summary>
/// Where a map's tiles are, with {z}, {x} and {y} in the address, and {s} when it has subdomains. With the type "WMS", it is
/// a web map service, which draws the tiles on request.
/// </summary>
internal sealed record MapLayer(string Url, string? Attribution, string? Type)
{
    public IReadOnlyList<string>? Subdomains { get; init; }

    /// <summary>The map is without the layer when it is zoomed further out than this.</summary>
    public int MinZoom { get; init; }

    /// <summary>The map is without the layer when it is zoomed further in than this.</summary>
    public int MaxZoom { get; init; } = 18;

    /// <summary>The names of what a web map service draws, separated by commas.</summary>
    public string Layers { get; init; } = "";

    public string Format { get; init; } = "image/jpeg";

    public string Version { get; init; } = "1.1.1";

    public bool Transparent { get; init; }

    /// <summary>Whether a web map service wants the names of its parameters in capital letters.</summary>
    public bool Uppercase { get; init; }
}

internal sealed record ImageSettings(ImageSource? Image);

/// <summary>An image, with an address for each language it differs in.</summary>
internal sealed record ImageSource(IReadOnlyDictionary<string, string>? Src, string? Width, string? Align);

internal sealed record AttachmentListSettings
{
    public IReadOnlyList<string>? DataTypeIds { get; init; }

    public bool ShowDataTypeDescriptions { get; init; }

    public bool GroupByDataTypeGrouping { get; init; }

    public bool Links { get; init; } = true;
}

internal sealed record InstanceInformationSettings(InstanceInformationElements? Elements);

internal sealed record InstanceInformationElements
{
    public bool DateSent { get; init; } = true;

    public bool Sender { get; init; } = true;

    public bool Receiver { get; init; } = true;

    public bool ReferenceNumber { get; init; } = true;
}

internal sealed record OptionsSettings
{
    public string? OptionsId { get; init; }

    public IReadOnlyList<OptionSettings>? Options { get; init; }

    public OptionsSourceSettings? Source { get; init; }

    public IReadOnlyDictionary<string, Expression>? QueryParameters { get; init; }

    /// <summary>Whether to offer an option, which the expression asks about with the function "value".</summary>
    public Expression? OptionFilter { get; init; }

    /// <summary>"asc" or "desc" when the options are in the order of their labels.</summary>
    public string? SortOrder { get; init; }

    /// <summary>"row" or "column", or null when it depends on how many options there are.</summary>
    public string? Layout { get; init; }
}

internal sealed record OptionSettings(JsonElement Value, string Label);

/// <summary>Options made from the rows of a repeating group.</summary>
internal sealed record OptionsSourceSettings(string Group, Expression Label, string Value, string? DataType);

internal sealed record LegacySummarySettings
{
    public required string ComponentRef { get; init; }

    public bool LargeGroup { get; init; }

    public IReadOnlyList<string> ExcludedChildren { get; init; } = [];

    public LegacySummaryDisplay? Display { get; init; }
}

internal sealed record LegacySummaryDisplay(bool HideBottomBorder);

internal sealed record SummarySettings
{
    public SummaryTarget? Target { get; init; }

    public bool ShowPageInAccordion { get; init; }

    public bool? IsCompact { get; init; }

    public bool HideEmptyFields { get; init; }

    public IReadOnlyList<SummaryOverride> Overrides { get; init; } = [];
}

internal sealed record SummaryTarget(string? Type, string? Id, string? TaskId);

/// <summary>How a summary shows one component, every component of a type, or a page.</summary>
internal sealed record SummaryOverride
{
    public string? ComponentId { get; init; }

    public string? ComponentType { get; init; }

    public string? PageId { get; init; }

    public bool? Hidden { get; init; }

    public string? EmptyFieldText { get; init; }

    /// <summary>For a RepeatingGroup: "table", or the rows below each other.</summary>
    public string? Display { get; init; }

    /// <summary>For Checkboxes and MultipleSelect: "list" or "string".</summary>
    public string? DisplayType { get; init; }

    public bool? HideEmptyRows { get; init; }
}
