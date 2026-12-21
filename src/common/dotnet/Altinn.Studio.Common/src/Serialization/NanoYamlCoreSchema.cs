using System;
using System.Globalization;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Resolves plain YAML scalars according to the YAML 1.2 core schema
/// (https://yaml.org/spec/1.2.2/#1023-core-schema). YAML 1.1 forms such as
/// <c>yes</c>, <c>on</c>, <c>0b1010</c>, and <c>1_000</c> remain strings.
/// </summary>
internal static class NanoYamlCoreSchema
{
    internal static NanoYamlType Resolve(ReadOnlySpan<char> text)
    {
        if (IsNull(text))
        {
            return NanoYamlType.Null;
        }

        if (IsBoolean(text))
        {
            return NanoYamlType.Boolean;
        }

        if (IsInteger(text))
        {
            return NanoYamlType.Integer;
        }

        if (IsFloat(text))
        {
            return NanoYamlType.Float;
        }

        return NanoYamlType.String;
    }

    internal static bool IsNull(ReadOnlySpan<char> text) =>
        text.Length == 0
        || (text.Length == 1 && text[0] == '~')
        || (
            text.Length == 4
            && (
                text.SequenceEqual("null".AsSpan())
                || text.SequenceEqual("Null".AsSpan())
                || text.SequenceEqual("NULL".AsSpan())
            )
        );

    internal static bool IsBoolean(ReadOnlySpan<char> text) =>
        (
            text.Length == 4
            && (
                text.SequenceEqual("true".AsSpan())
                || text.SequenceEqual("True".AsSpan())
                || text.SequenceEqual("TRUE".AsSpan())
            )
        )
        || (
            text.Length == 5
            && (
                text.SequenceEqual("false".AsSpan())
                || text.SequenceEqual("False".AsSpan())
                || text.SequenceEqual("FALSE".AsSpan())
            )
        );

    // [-+]? [0-9]+, 0o [0-7]+ or 0x [0-9a-fA-F]+
    internal static bool IsInteger(ReadOnlySpan<char> text)
    {
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            bool octal = text[1] == 'o';
            for (int i = 2; i < text.Length; i++)
            {
                char c = text[i];
                bool valid = octal
                    ? c is >= '0' and <= '7'
                    : IsDigit(c) || c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
                if (!valid)
                {
                    return false;
                }
            }

            return true;
        }

        int i0 = text.Length > 0 && text[0] is '-' or '+' ? 1 : 0;
        int end = i0;
        return Digits(text, ref end) > 0 && end == text.Length;
    }

    internal static bool TryParseInt64(ReadOnlySpan<char> text, out long value)
    {
        value = 0;
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            ulong radix = text[1] == 'o' ? 8UL : 16UL;
            ulong acc = 0;
            for (int i = 2; i < text.Length; i++)
            {
                char c = text[i];
                int digit = c switch
                {
                    >= '0' and <= '9' => c - '0',
                    >= 'a' and <= 'f' => c - 'a' + 10,
                    >= 'A' and <= 'F' => c - 'A' + 10,
                    _ => -1,
                };
                if (digit < 0 || (ulong)digit >= radix)
                {
                    return false;
                }

                if (acc > ((ulong)long.MaxValue - (ulong)digit) / radix)
                {
                    return false;
                }

                acc = (acc * radix) + (ulong)digit;
            }

            value = (long)acc;
            return true;
        }

        return NanoNumbers.TryParseInt64(text, out value);
    }

    internal static bool TryParseInt32(ReadOnlySpan<char> text, out int value)
    {
        if (TryParseInt64(text, out long wide) && wide is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)wide;
            return true;
        }

        value = 0;
        return false;
    }

    internal static bool TryParseDouble(ReadOnlySpan<char> text, out double value)
    {
        if (IsPositiveInf(text))
        {
            value = double.PositiveInfinity;
            return true;
        }

        if (IsNegativeInf(text))
        {
            value = double.NegativeInfinity;
            return true;
        }

        if (IsNaN(text))
        {
            value = double.NaN;
            return true;
        }

        // An octal or hexadecimal integer, whose value is its digits' whatever its size.
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            int radix = text[1] == 'o' ? 8 : 16;
            value = 0;
            for (int i = 2; i < text.Length; i++)
            {
                char c = text[i];
                int digit = c switch
                {
                    >= '0' and <= '9' => c - '0',
                    >= 'a' and <= 'f' => c - 'a' + 10,
                    >= 'A' and <= 'F' => c - 'A' + 10,
                    _ => radix,
                };
                if (digit >= radix)
                {
                    return false;
                }

                value = (value * radix) + digit;
            }

            return true;
        }

        if (!IsInteger(text) && !IsFloat(text))
        {
            value = 0;
            return false;
        }

        value = NanoNumbers.ParseDouble(text);
        return true;
    }

    // [-+]? ( \. [0-9]+ | [0-9]+ ( \. [0-9]* )? ) ( [eE] [-+]? [0-9]+ )?, and infinities / NaN.
    internal static bool IsFloat(ReadOnlySpan<char> text)
    {
        if (IsPositiveInf(text) || IsNegativeInf(text) || IsNaN(text))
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

    private static bool IsPositiveInf(ReadOnlySpan<char> text) =>
        (
            text.Length == 4
            && (
                text.SequenceEqual(".inf".AsSpan())
                || text.SequenceEqual(".Inf".AsSpan())
                || text.SequenceEqual(".INF".AsSpan())
            )
        )
        || (
            text.Length == 5
            && (
                text.SequenceEqual("+.inf".AsSpan())
                || text.SequenceEqual("+.Inf".AsSpan())
                || text.SequenceEqual("+.INF".AsSpan())
            )
        );

    private static bool IsNegativeInf(ReadOnlySpan<char> text) =>
        text.Length == 5
        && (
            text.SequenceEqual("-.inf".AsSpan())
            || text.SequenceEqual("-.Inf".AsSpan())
            || text.SequenceEqual("-.INF".AsSpan())
        );

    private static bool IsNaN(ReadOnlySpan<char> text) =>
        text.Length == 4
        && (
            text.SequenceEqual(".nan".AsSpan())
            || text.SequenceEqual(".NaN".AsSpan())
            || text.SequenceEqual(".NAN".AsSpan())
        );

    private static int Digits(ReadOnlySpan<char> text, ref int i)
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
