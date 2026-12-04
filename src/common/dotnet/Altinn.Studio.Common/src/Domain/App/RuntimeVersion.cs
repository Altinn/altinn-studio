using System;
using System.Globalization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A version of the runtime contract, the contract between an app and the runtime it runs in, such as 9. The runtime
/// gives each deploy the setup of its runtime version.
/// </summary>
/// <remarks>
/// It is independent of the major version of the Altinn.App libraries, and of the schema version of
/// <c>deployment/app.yaml</c>. It starts at 9, the major version of the libraries that first implement it, and the
/// contract file lists the versions that exist. A release without one gets the setup v8 apps have.
/// It is a struct, so <c>default</c> is an instance that no parsing produced. Reading its number throws.
/// </remarks>
public readonly record struct RuntimeVersion : IComparable<RuntimeVersion>
{
    /// <summary>The first runtime version.</summary>
    public const int First = 9;

    // No more digits than a version would need for a very long time, so that a label is never a number out of range.
    private const int MaxDigits = 4;

    private readonly int _number;

    private RuntimeVersion(int number)
    {
        _number = number;
    }

    /// <summary>The version's number, such as 9.</summary>
    /// <exception cref="InvalidOperationException">This is the default value of the type.</exception>
    public int Number => _number >= First ? _number : throw DefaultValue.Of(nameof(RuntimeVersion));

    /// <summary>Creates a runtime version from its number, which is <see cref="First"/> or later.</summary>
    public static bool TryCreate(long number, out RuntimeVersion version)
    {
        bool valid = number is >= First and <= 9999;
        version = valid ? new RuntimeVersion((int)number) : default;
        return valid;
    }

    /// <summary>
    /// Parses a runtime version as an image label holds it: the number in decimal digits, without a sign, spaces or
    /// leading zeros.
    /// </summary>
    public static bool TryParse(string? value, out RuntimeVersion version)
    {
        version = default;
        if (value is null || value.Length is 0 or > MaxDigits || value[0] == '0')
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return TryCreate(int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture), out version);
    }

    /// <inheritdoc />
    public int CompareTo(RuntimeVersion other) => Number.CompareTo(other.Number);

    /// <summary>Whether <paramref name="left"/> comes before <paramref name="right"/>.</summary>
    public static bool operator <(RuntimeVersion left, RuntimeVersion right) => left.CompareTo(right) < 0;

    /// <summary>Whether <paramref name="left"/> comes before <paramref name="right"/>, or is the same.</summary>
    public static bool operator <=(RuntimeVersion left, RuntimeVersion right) => left.CompareTo(right) <= 0;

    /// <summary>Whether <paramref name="left"/> comes after <paramref name="right"/>.</summary>
    public static bool operator >(RuntimeVersion left, RuntimeVersion right) => left.CompareTo(right) > 0;

    /// <summary>Whether <paramref name="left"/> comes after <paramref name="right"/>, or is the same.</summary>
    public static bool operator >=(RuntimeVersion left, RuntimeVersion right) => left.CompareTo(right) >= 0;

    /// <summary>The number in decimal digits, as an image label holds it.</summary>
    public override string ToString() =>
        _number >= First ? _number.ToString(CultureInfo.InvariantCulture) : string.Empty;
}
