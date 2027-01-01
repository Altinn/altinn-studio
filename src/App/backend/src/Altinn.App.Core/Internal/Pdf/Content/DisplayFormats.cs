using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Language;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Formats dates, sizes and names of files the way a PDF shows them.</summary>
internal static class DisplayFormats
{
    public static readonly TimeZoneInfo NorwegianTime = FindTimeZoneOrUtc("Europe/Oslo");

    /// <summary>
    /// An app that brings its own image, such as Alpine, may have no time zone data. Its PDFs must still be made.
    /// </summary>
    internal static TimeZoneInfo FindTimeZoneOrUtc(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var timeZone) ? timeZone : TimeZoneInfo.Utc;

    /// <summary>
    /// How dates are written when the app has not chosen a format. English has the month in letters, since its readers can
    /// take 05.06 for the 6th of May, and Norwegian ones 06/05 for the same day.
    /// </summary>
    private static string GetDateFormat(string language) => language == LanguageConst.En ? "d MMM yyyy" : "dd.MM.yyyy";

    /// <summary>A moment in Norwegian time, with the separator between the date and the time.</summary>
    public static string Moment(DateTimeOffset moment, string separator, string language) =>
        TimeZoneInfo
            .ConvertTime(moment, NorwegianTime)
            .ToString($"{GetDateFormat(language)}'{separator}'HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The date in the format, or the value itself when it is not a date.</summary>
    public static string Date(string value, string? format, string language)
    {
        try
        {
            DateTimeOffset? date = UnicodeDateTimeTokenConverter.Parse(value, out bool hasTimeZone);
            if (hasTimeZone && date is { } time)
            {
                date = TimeZoneInfo.ConvertTime(time, NorwegianTime);
            }

            format = string.IsNullOrEmpty(format) ? GetDateFormat(language) : format;
            return UnicodeDateTimeTokenConverter.Format(date, format, language) ?? value;
        }
        catch (ExpressionEvaluatorTypeErrorException)
        {
            return value;
        }
    }

    /// <summary>The date as the form shows it, which conditions compare it with.</summary>
    public static string DateInForm(string value, string? format, string language)
    {
        bool isAmerican = string.IsNullOrEmpty(format) && language == LanguageConst.En;
        return Date(value, isAmerican ? "MM/dd/yyyy" : format, language);
    }

    /// <summary>An amount of money, with two decimals when there are any.</summary>
    public static string Amount(decimal amount, string language)
    {
        var format = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        if (language != LanguageConst.En)
        {
            format.NumberGroupSeparator = "\u00a0";
            format.NumberDecimalSeparator = ",";
        }

        return amount.ToString(amount == decimal.Truncate(amount) ? "#,##0" : "#,##0.00", format);
    }

    /// <summary>
    /// The name of a file without the characters that turn the direction of text, since they can make an .exe look like a
    /// .pdf. Arabic and Hebrew letters have their direction without them.
    /// </summary>
    [return: NotNullIfNotNull(nameof(name))]
    public static string? FileName(string? name) =>
        name is null
            ? null
            : string.Concat(
                name.Where(character =>
                    character is not ((>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069'))
                )
            );

    public static string FileSize(long bytes, int decimals, string language)
    {
        return bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => Round(bytes / 1024d) + " KB",
            _ => Round(bytes / (1024d * 1024d)) + " MB",
        };

        string Round(double size)
        {
            string rounded = Math.Round(size, decimals, MidpointRounding.AwayFromZero)
                .ToString($"F{decimals}", CultureInfo.InvariantCulture);
            return language == LanguageConst.En ? rounded : rounded.Replace('.', ',');
        }
    }
}
