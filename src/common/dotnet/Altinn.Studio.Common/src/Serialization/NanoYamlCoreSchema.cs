using System;
using System.Globalization;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Resolves plain scalars by the YAML 1.2 core schema (https://yaml.org/spec/1.2.2/#1023-core-schema). It knows none
/// of the YAML 1.1 forms, such as yes, on, 0b1010 or 1_000, which stay strings.
/// </summary>
internal static class YamlCoreSchema
{
    public static YamlScalarType Resolve(string text) =>
        text switch
        {
            "" or "~" or "null" or "Null" or "NULL" => YamlScalarType.Null,
            "true" or "True" or "TRUE" or "false" or "False" or "FALSE" => YamlScalarType.Boolean,
            _ when IsInteger(text) => YamlScalarType.Integer,
            _ when IsFloat(text) => YamlScalarType.Float,
            _ => YamlScalarType.String,
        };

    // [-+]? [0-9]+, 0o [0-7]+ or 0x [0-9a-fA-F]+
    private static bool IsInteger(string text)
    {
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            bool octal = text[1] == 'o';
            for (int i = 2; i < text.Length; i++)
            {
                char c = text[i];
                bool valid = octal ? c is >= '0' and <= '7' : IsDigit(c) || c is >= 'a' and <= 'f' or >= 'A' and <= 'F';
                if (!valid)
                {
                    return false;
                }
            }

            return true;
        }

        int start = text.Length > 0 && text[0] is '-' or '+' ? 1 : 0;
        int end = start;
        return Digits(text, ref end) > 0 && end == text.Length;
    }

    public static bool TryParseInteger(string text, out long value)
    {
        value = 0;
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            // Convert reads 16 hexadecimal digits as a negative number, so it reads them as unsigned.
            try
            {
                ulong unsigned = Convert.ToUInt64(text.Substring(2), text[1] == 'o' ? 8 : 16);
                if (unsigned > long.MaxValue)
                {
                    return false;
                }

                value = (long)unsigned;
                return true;
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    // [-+]? ( \. [0-9]+ | [0-9]+ ( \. [0-9]* )? ) ( [eE] [-+]? [0-9]+ )?, and the infinities and NaN.
    private static bool IsFloat(string text)
    {
        if (text is ".inf" or ".Inf" or ".INF" or "+.inf" or "+.Inf" or "+.INF" or "-.inf" or "-.Inf" or "-.INF")
        {
            return true;
        }

        if (text is ".nan" or ".NaN" or ".NAN")
        {
            return true;
        }

        int i = text.Length > 0 && text[0] is '-' or '+' ? 1 : 0;
        int whole = Digits(text, ref i);
        int fraction = 0;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            fraction = Digits(text, ref i);
        }

        if (whole == 0 && fraction == 0)
        {
            return false;
        }

        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i < text.Length && text[i] is '-' or '+')
            {
                i++;
            }

            if (Digits(text, ref i) == 0)
            {
                return false;
            }
        }

        return i == text.Length;
    }

    private static int Digits(string text, ref int i)
    {
        int start = i;
        while (i < text.Length && IsDigit(text[i]))
        {
            i++;
        }

        return i - start;
    }

    private static bool IsDigit(char c) => c is >= '0' and <= '9';
}
