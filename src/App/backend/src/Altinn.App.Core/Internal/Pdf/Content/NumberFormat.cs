using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Formats numbers the way the app shows them. The digits stay as they are, so numbers such as national identity numbers
/// keep their leading zeros, and amounts are never rounded up.
/// </summary>
internal sealed partial class NumberFormat
{
    private const string NonBreakingSpace = "\u00a0";

    /// <summary>The symbols of units in Norwegian and in English, as browsers have them.</summary>
    private static readonly Dictionary<string, (string Norwegian, string English)> _units = new(StringComparer.Ordinal)
    {
        ["celsius"] = ("°C", "°C"),
        ["centimeter"] = ("cm", "cm"),
        ["day"] = ("d", "days"),
        ["degree"] = ("°", "deg"),
        ["foot"] = ("fot", "ft"),
        ["gram"] = ("g", "g"),
        ["hectare"] = ("ha", "ha"),
        ["hour"] = ("t", "hr"),
        ["kilogram"] = ("kg", "kg"),
        ["kilometer"] = ("km", "km"),
        ["liter"] = ("l", "L"),
        ["meter"] = ("m", "m"),
        ["mile-scandinavian"] = ("mil", "smi"),
        ["milliliter"] = ("ml", "mL"),
        ["millimeter"] = ("mm", "mm"),
        ["minute"] = ("min", "min"),
        ["month"] = ("md.", "mths"),
        ["percent"] = ("%", "%"),
        ["second"] = ("sek", "sec"),
        ["week"] = ("u", "wks"),
        ["year"] = ("år", "yrs"),
    };

    /// <summary>The symbols of currencies that are not known by their codes, in Norwegian and in English.</summary>
    private static readonly Dictionary<string, (string Norwegian, string English)> _currencies = new(
        StringComparer.Ordinal
    )
    {
        ["EUR"] = ("€", "€"),
        ["GBP"] = ("£", "£"),
        ["JPY"] = ("JPY", "¥"),
        ["NOK"] = ("kr", "NOK"),
        ["USD"] = ("USD", "$"),
    };

    public string ThousandSeparator { get; init; } = "";

    public string DecimalSeparator { get; init; } = ".";

    public string Prefix { get; init; } = "";

    public string Suffix { get; init; } = "";

    public int? DecimalScale { get; init; }

    public bool HasFixedScale { get; init; }

    /// <summary>A pattern with a # for each digit, instead of the settings above.</summary>
    public string? Pattern { get; init; }

    public string Mask { get; init; } = " ";

    /// <summary>The format the app has set, with its expressions evaluated where the component is.</summary>
    public static async Task<NumberFormat> Create(
        NumberFormatting settings,
        string language,
        PrintExpressions expressions,
        ComponentContext context
    )
    {
        bool isEnglish = language == LanguageConst.En;
        string? symbol = settings.Currency is { } currency
            ? GetSymbol(currency, _currencies)
            : GetSymbol(settings.Unit, _units);
        bool isBefore = settings.Currency is null ? settings.Position == "prefix" : settings.Position != "suffix";
        NumberPattern number = settings.Number ?? new NumberPattern();
        return new NumberFormat
        {
            ThousandSeparator = await Get(
                number.ThousandSeparator,
                symbol is null ? ""
                    : isEnglish ? ","
                    : NonBreakingSpace
            ),
            DecimalSeparator = await Get(number.DecimalSeparator, symbol is null || isEnglish ? "." : ","),
            Prefix = await Get(number.Prefix, isBefore && symbol is not null ? $"{symbol} " : ""),
            Suffix = await Get(number.Suffix, !isBefore && symbol is not null ? $" {symbol}" : ""),
            DecimalScale = number.DecimalScale,
            HasFixedScale = number.FixedDecimalScale,
            Pattern = number.Format is null ? null : await Get(number.Format, ""),
            Mask = number.Mask ?? " ",
        };

        string? GetSymbol(string? name, Dictionary<string, (string Norwegian, string English)> symbols) =>
            name is not null && symbols.TryGetValue(name, out (string Norwegian, string English) known)
                ? (isEnglish ? known.English : known.Norwegian)
                : name;

        async Task<string> Get(Expression? setting, string standard)
        {
            if (setting is not { } expression)
            {
                return standard;
            }

            ExpressionValue value = await expressions.Evaluate(expression, context);
            return value.ValueKind switch
            {
                JsonValueKind.True => ",",
                JsonValueKind.False => "",
                _ => value.ToStringForText() ?? standard,
            };
        }
    }

    /// <summary>
    /// The number in the format. A value that is not a number, such as one that the app has formatted itself, only gets
    /// what is before and after it.
    /// </summary>
    public string Format(string value)
    {
        if (Pattern is not null)
        {
            return FillPattern(Pattern, value);
        }

        if (Number().Match(value) is not { Success: true } number)
        {
            return Prefix + value + Suffix;
        }

        string whole = number.Groups["whole"].Value;
        string decimals = number.Groups["decimals"].Value;
        if (DecimalScale is { } scale)
        {
            decimals = decimals[..Math.Min(scale, decimals.Length)];
            decimals = HasFixedScale ? decimals.PadRight(scale, '0') : decimals;
        }

        if (ThousandSeparator.Length > 0)
        {
            whole = ThousandsEnd().Replace(whole, ThousandSeparator);
        }

        string sign = number.Groups["sign"].Value;
        return $"{sign}{Prefix}{whole}{(decimals.Length > 0 ? DecimalSeparator : "")}{decimals}{Suffix}";
    }

    private string FillPattern(string pattern, string value)
    {
        var filled = new StringBuilder();
        int next = 0;
        foreach (char character in pattern)
        {
            if (character != '#')
            {
                filled.Append(character);
            }
            else if (next < value.Length)
            {
                filled.Append(value[next++]);
            }
            else
            {
                filled.Append(Mask);
            }
        }

        return filled.ToString();
    }

    [GeneratedRegex(@"^(?<sign>-?)(?<whole>\d+)(\.(?<decimals>\d+))?$")]
    private static partial Regex Number();

    /// <summary>The places in a whole number with a multiple of three digits after them.</summary>
    [GeneratedRegex(@"(?<=\d)(?=(\d{3})+$)")]
    private static partial Regex ThousandsEnd();
}
