using System.Globalization;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Reads the widths and alignments that layouts give images and columns.</summary>
internal static class Widths
{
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
