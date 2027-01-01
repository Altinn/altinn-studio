using System.Globalization;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Reads the widths and alignments that layouts give images and columns.</summary>
internal static class Widths
{
    /// <summary>The width of the app in a PDF, which widths in pixels are part of.</summary>
    private const double PrintWidth = 650;

    /// <summary>The part of the available width, up to 1, or null when it depends on the content.</summary>
    public static double? GetShare(string? width) =>
        (GetPercentage(width) ?? GetPixels(width) / PrintWidth) is { } share ? Math.Min(1, share) : null;

    /// <summary>
    /// The part of its table that a column in a grid or a repeating group asks for. The frontend sets aside some of a
    /// percentage for padding (getColumnStyles in formComponentUtils.ts).
    /// </summary>
    public static double? GetColumnShare(string? width) => GetShare(width) * (GetPercentage(width) is null ? 1 : 0.837);

    /// <summary>Gives the first and the last column what the others set aside (columnWidth in BaseTable.module.css).</summary>
    public static IReadOnlyList<double?> WidenOuterColumns(IReadOnlyList<double?> shares) =>
        [.. shares.Select((share, column) => column == 0 || column == shares.Count - 1 ? share + 0.0815 : share)];

    public static Alignment GetAlignment(string? setting) =>
        setting switch
        {
            "center" => Alignment.Center,
            "right" or "flex-end" => Alignment.End,
            _ => Alignment.Start,
        };

    /// <summary>The percentage as a fraction, or null when the width is not one.</summary>
    public static double? GetPercentage(string? width) => Parse(width, "%") / 100;

    /// <summary>The number of pixels, or null when the width is not in pixels.</summary>
    public static double? GetPixels(string? width) => Parse(width, "px");

    private static double? Parse(string? width, string unit) =>
        width?.Trim() is { } text
        && text.EndsWith(unit, StringComparison.Ordinal)
        && double.TryParse(
            text.AsSpan(0, text.Length - unit.Length),
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowTrailingWhite,
            CultureInfo.InvariantCulture,
            out double value
        )
            ? value
            : null;
}
