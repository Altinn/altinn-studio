using System.Text.Json;
using System.Text.Json.Serialization;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// What a PDF says, with every text, value and condition resolved. It says what things are and what they are in. How that
/// looks is decided where it is printed.
/// </summary>
internal sealed record PdfDocument
{
    /// <summary>A property that is not sent has the value that it has when nobody sets it.</summary>
    public static JsonSerializerOptions JsonOptions { get; } =
        new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

    public required string Language { get; init; }

    /// <summary>The app's name, which every PDF has in its metadata.</summary>
    public required string Name { get; init; }

    /// <summary>The app's name as the PDF's heading, or null when the app hides it.</summary>
    public string? Heading { get; init; }

    public string? Owner { get; init; }

    public Logo? Logo { get; init; }

    public Footer? Footer { get; init; }

    public required IReadOnlyList<Block> Blocks { get; init; }
}

/// <param name="Data">The image file.</param>
/// <param name="Alt">What the logo is of.</param>
/// <param name="Size">How large it is.</param>
/// <param name="Owner">The owner's name beside the logo, or null when the app does not show it there.</param>
internal sealed record Logo(byte[] Data, string? Alt, LogoSize Size, string? Owner);

internal enum LogoSize
{
    Small,
    Medium,
    Large,
}

/// <summary>What the footer says besides the page number. A preview only has the notice.</summary>
internal sealed record Footer(string? Notice, string? Title = null, string? Generated = null, string? Reference = null);

/// <summary>
/// A piece of the content. Texts are Markdown with HTML in it, as in the app's text resources, unless they say otherwise.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Heading), "heading")]
[JsonDerivedType(typeof(Text), "text")]
[JsonDerivedType(typeof(Html), "html")]
[JsonDerivedType(typeof(Link), "link")]
[JsonDerivedType(typeof(Divider), "divider")]
[JsonDerivedType(typeof(Notice), "notice")]
[JsonDerivedType(typeof(Field), "field")]
[JsonDerivedType(typeof(Attachment), "attachment")]
[JsonDerivedType(typeof(Signature), "signature")]
[JsonDerivedType(typeof(Facts), "facts")]
[JsonDerivedType(typeof(Group), "group")]
[JsonDerivedType(typeof(Rows), "rows")]
[JsonDerivedType(typeof(Table), "table")]
[JsonDerivedType(typeof(Image), "image")]
internal abstract record Block
{
    /// <summary>The columns that the block spans, of twelve. Null is a line of its own.</summary>
    public int? Width { get; init; }

    public bool BreakBefore { get; init; }

    public bool BreakAfter { get; init; }
}

/// <param name="Level">The level of the headings that it looks like. Its level in the PDF's structure has no gaps.</param>
/// <param name="Content">The text.</param>
internal sealed record Heading(int Level, string Content) : Block;

/// <summary>A text, or room beside other blocks when it is empty.</summary>
internal sealed record Text(string Content) : Block;

/// <summary>A web page inside the form. It is not Markdown, where a blank line would end the HTML.</summary>
internal sealed record Html(string Content) : Block;

/// <summary>A link on a line of its own, or only its text when the address is the app's own.</summary>
internal sealed record Link(string Content, string Address) : Block;

internal sealed record Divider : Block;

/// <param name="Kind">Which of the app's components it is.</param>
/// <param name="Severity">"info", "success", "warning", or "danger" and "error", which are the same.</param>
/// <param name="Title">The title.</param>
/// <param name="Content">The text.</param>
internal sealed record Notice(NoticeKind Kind, string Severity, string? Title, string? Content) : Block
{
    public bool HasNoIcon { get; init; }

    /// <summary>What the icon says to a screen reader. Without it, the icon is decoration.</summary>
    public string? IconAlt { get; init; }
}

internal enum NoticeKind
{
    Panel,
    Alert,
}

/// <summary>An answer with its label. In a table cell, where the table has the labels, it is the answer alone.</summary>
internal sealed record Field(string? Label, string? Description, Answer Answer) : Block
{
    public FieldKind Kind { get; init; }

    /// <summary>
    /// Where the layout puts the label, or null when that depends on what the field is in, which most often is above.
    /// </summary>
    public LabelPlacement? LabelPlacement { get; init; }
}

internal enum FieldKind
{
    /// <summary>Something that the user has been asked for.</summary>
    Asked,

    /// <summary>A value that the layout gives.</summary>
    Given,

    /// <summary>Files that the user has not uploaded. Its label looks like the title of the table that would have them.</summary>
    Upload,
}

internal enum LabelPlacement
{
    /// <summary>The answer follows right after the label.</summary>
    SameLine,

    /// <summary>The label and the answer have half of the width each.</summary>
    Beside,
}

/// <summary>What the user has answered, or what the layout says instead.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Value), "value")]
[JsonDerivedType(typeof(Label), "label")]
[JsonDerivedType(typeof(NoAnswer), "none")]
[JsonDerivedType(typeof(LabelList), "list")]
[JsonDerivedType(typeof(Choices), "choices")]
[JsonDerivedType(typeof(FileTransfer), "transfer")]
[JsonDerivedType(typeof(Picture), "picture")]
[JsonDerivedType(typeof(Map), "map")]
internal abstract record Answer;

/// <summary>Plain text, where line breaks count.</summary>
internal sealed record Value(string Content) : Answer;

/// <summary>A text of the app's, such as the label of an option.</summary>
internal sealed record Label(string Content) : Answer;

/// <param name="Content">Plain text that says there is no answer.</param>
internal sealed record NoAnswer(string Content) : Answer;

/// <summary>Several texts of the app's, below each other.</summary>
internal sealed record LabelList(IReadOnlyList<string> Items) : Answer;

/// <summary>Everything that the user could choose, and what they did choose.</summary>
internal sealed record Choices(IReadOnlyList<Choice> Items) : Answer
{
    /// <summary>Whether only one of them can be chosen.</summary>
    public bool IsSingle { get; init; }

    /// <summary>Whether they are beside each other.</summary>
    public bool IsRow { get; init; }

    /// <summary>What the box of a choice says to a screen reader when it is chosen.</summary>
    public string? ChosenAlt { get; init; }

    /// <summary>What it says when it is not.</summary>
    public string? NotChosenAlt { get; init; }
}

internal sealed record Choice(string Content, bool IsChosen);

/// <summary>A file that is sent to someone. The texts are plain.</summary>
/// <param name="Name">The name of the file.</param>
/// <param name="Id">A text with the ID that Altinn Broker gave it.</param>
/// <param name="Status">How far it has come.</param>
/// <param name="Severity">How good that is, as a severity that a <see cref="Notice"/> can have.</param>
internal sealed record FileTransfer(string Name, string Id, string Status, string Severity) : Answer;

/// <summary>A picture that the user has uploaded.</summary>
internal sealed record Picture(byte[] Data, string? Alt) : Answer;

/// <summary>A map with what is on it. All places are pixels from its upper left corner.</summary>
/// <param name="Width">The width that the places are given in.</param>
/// <param name="Height">The height that the places are given in.</param>
/// <param name="Tiles">The pieces of the map, the lowest layer first.</param>
/// <param name="Attribution">Who made the map, which their licenses require.</param>
internal sealed record Map(int Width, int Height, IReadOnlyList<MapTile> Tiles, string Attribution) : Answer
{
    public IReadOnlyList<MapShape> Shapes { get; init; } = [];

    public IReadOnlyList<MapPoint> Markers { get; init; } = [];

    public IReadOnlyList<MapLabel> Labels { get; init; } = [];

    /// <summary>The place that the user has chosen, in words.</summary>
    public string? Location { get; init; }
}

/// <summary>A square image, and where its upper left corner is.</summary>
internal sealed record MapTile(byte[] Data, double X, double Y);

internal readonly record struct MapPoint(double X, double Y);

/// <summary>Lines on a map, or the outlines of an area and the holes in it.</summary>
internal sealed record MapShape(IReadOnlyList<IReadOnlyList<MapPoint>> Lines, bool IsArea);

internal sealed record MapLabel(string Content, MapPoint Place);

/// <param name="Name">The name of a file, which is plain text.</param>
internal sealed record Attachment(string Name) : Block
{
    /// <summary>Whether it looks like a link, as it does where the user can open it from the app.</summary>
    public bool IsLink { get; init; }
}

/// <param name="Signer">Who signed, in plain text.</param>
/// <param name="Time">A plain text that says when.</param>
internal sealed record Signature(string Signer, string Time) : Block;

/// <summary>Names and values that are plain text.</summary>
internal sealed record Facts(IReadOnlyList<Fact> Items) : Block
{
    /// <summary>Whether the values stand out, as answers do.</summary>
    public bool HasStrongValues { get; init; }
}

internal sealed record Fact(string Name, string Value);

/// <summary>Blocks that belong together, with a title and a help text when they have them.</summary>
internal sealed record Group(IReadOnlyList<Block> Blocks) : Block
{
    public GroupKind Kind { get; init; }

    public string? Title { get; init; }

    /// <summary>The level of the headings that the title looks like, or null for the standard one.</summary>
    public int? TitleLevel { get; init; }

    public string? Description { get; init; }
}

/// <summary>What a group is, which also decides how what is in it looks, however deep it is.</summary>
internal enum GroupKind
{
    Plain,

    /// <summary>A group in a group in a summary.</summary>
    Outlined,

    Panel,

    Indented,

    Accordion,

    /// <summary>Accordions that belong together.</summary>
    Accordions,

    /// <summary>A page of the form, with its name in a band across the PDF.</summary>
    Page,

    /// <summary>One or more pages of the form without their names.</summary>
    OpenPage,

    /// <summary>
    /// What Altinn knows about the instance, such as who paid or signed. Its title stands out more than those of other
    /// groups.
    /// </summary>
    AboutTheInstance,

    /// <summary>A summary with each answer right after its label.</summary>
    CompactSummary,

    /// <summary>
    /// The older Summary, where the labels stand out and not the answers, and each field has a line below it. Several
    /// chosen options are lines without bullets.
    /// </summary>
    OldSummary,

    /// <summary>The same without the lines.</summary>
    OldSummaryWithoutLines,

    /// <summary>A box in the older Summary, where the fields are on one line each.</summary>
    Box,

    /// <summary>The answers of a Grid in the older Summary, below each other. There is no line below the last one.</summary>
    GridAnswers,
}

/// <summary>The rows of a repeating group below each other, each with its own blocks.</summary>
internal sealed record Rows(IReadOnlyList<IReadOnlyList<Block>> Items) : Block
{
    public string? Title { get; init; }

    public string? Description { get; init; }

    /// <summary>Whether the repeating group is in another component.</summary>
    public bool IsNested { get; init; }
}

internal sealed record Table(TableKind Kind, IReadOnlyList<TableRow> Rows) : Block
{
    public string? Title { get; init; }

    public string? Description { get; init; }

    /// <summary>The part of the table's width that each column has. Those without one share the rest.</summary>
    public IReadOnlyList<double?>? Widths { get; init; }
}

/// <summary>What the table is, since the app's tables do not all look the same.</summary>
internal enum TableKind
{
    Standard,

    RepeatingGroup,

    Grid,

    Subform,

    Files,

    /// <summary>Who signs, or what they sign.</summary>
    Signing,
}

internal sealed record TableRow(IReadOnlyList<TableCell> Cells)
{
    public bool IsHeader { get; init; }

    /// <summary>Whether the answers stand out from those in the other rows, as totals do.</summary>
    public bool IsTotal { get; init; }

    /// <summary>Whether the row is grey, as those are that the user cannot change.</summary>
    public bool IsReadOnly { get; init; }
}

internal sealed record TableCell(IReadOnlyList<Block> Blocks)
{
    /// <summary>A help text below the title of a column or a row.</summary>
    public string? Description { get; init; }

    /// <summary>How many columns it covers, or null for one.</summary>
    public int? ColumnSpan { get; init; }

    public Alignment Align { get; init; }
}

internal enum Alignment
{
    Start,
    Center,
    End,
}

/// <summary>An image of the app's, or what it is of when there is no image data.</summary>
internal sealed record Image(byte[]? Data, string? Alt) : Block
{
    /// <summary>
    /// The size as a part of the image's own size, or of the available width when the image is wider. Null is all of it.
    /// </summary>
    public double? Scale { get; init; }

    /// <summary>The most pixels the image is wide, or null when only the available width limits it.</summary>
    public double? MaxWidth { get; init; }

    public Alignment Align { get; init; }
}
