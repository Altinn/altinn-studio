namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Makes table cells that hold one text or one value, and rows of them.</summary>
internal static class Cells
{
    /// <summary>A cell with one of the app's texts, or a blank one.</summary>
    public static TableCell Text(string? text) => new(text is null ? [] : [new Text(text)]);

    /// <summary>A cell with plain text.</summary>
    public static TableCell Value(string? value) =>
        new([new Field(Label: null, Description: null, new Value(value ?? ""))]);

    public static TableRow Header(params IEnumerable<string?> texts) =>
        new([.. texts.Select(Text)]) { IsHeader = true };
}
