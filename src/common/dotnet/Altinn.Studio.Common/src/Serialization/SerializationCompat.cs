using System;
using System.Globalization;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Compatibility wrappers so <c>netstandard2.0</c> consumers (such as Roslyn analyzers) can compile
/// the serialization source files directly without spreading target-framework <c>#if</c> directives.
/// </summary>
internal static class SerializationCompat
{
    internal static void ThrowIfNull(object? argument, string parameterName)
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(argument, parameterName);
#else
        if (argument is null)
        {
            throw new ArgumentNullException(parameterName);
        }
#endif
    }

    internal static void ThrowIfDisposed(bool disposed, object instance)
    {
#if NET8_0_OR_GREATER
        ObjectDisposedException.ThrowIf(disposed, instance);
#else
        if (disposed)
        {
            throw new ObjectDisposedException(instance.GetType().Name);
        }
#endif
    }

    internal static bool TryParseDouble(ReadOnlySpan<char> span, out double value) =>
#if NET8_0_OR_GREATER
        double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
#else
        double.TryParse(span.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
#endif
}
