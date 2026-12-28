using System;

namespace Altinn.Studio.Common.Serialization;

/// <summary>Number parsing that the readers share.</summary>
internal static class NanoNumbers
{
    /// <summary>The value of decimal digits with an optional sign, when a long holds it. Allocates nothing.</summary>
    internal static bool TryParseInt64(ReadOnlySpan<char> text, out long value)
    {
        value = 0;
        bool negative = text.Length > 0 && text[0] == '-';
        int start = negative || (text.Length > 0 && text[0] == '+') ? 1 : 0;
        if (start == text.Length)
        {
            return false;
        }

        // Counted downwards, since the range of a long has one more negative value than positive.
        long result = 0;
        for (int i = start; i < text.Length; i++)
        {
            int digit = text[i] - '0';
            if (digit is < 0 or > 9 || result < (long.MinValue + digit) / 10)
            {
                return false;
            }

            result = (result * 10) - digit;
        }

        if (!negative && result == long.MinValue)
        {
            return false;
        }

        value = negative ? result : -result;
        return true;
    }

    /// <summary>The value of a number that the reader has checked the form of. One too large to hold is infinite.</summary>
    /// <remarks>Allocates a string of the number on <c>netstandard2.0</c>, which parses no span.</remarks>
    internal static double ParseDouble(ReadOnlySpan<char> text)
    {
        if (SerializationCompat.TryParseDouble(text, out double value))
        {
            return value;
        }

        return text.Length > 0 && text[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
    }
}
