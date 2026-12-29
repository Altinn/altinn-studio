using System.Collections.Immutable;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// Copies the collections of the application metadata between the legacy types and their immutable mirrors. A mirror
/// exposes a missing collection as an empty one and keeps whether it was missing, so a round trip still tells null
/// from empty.
/// </summary>
internal static class MetadataCopy
{
    public static ImmutableArray<T> ToImmutable<T>(IEnumerable<T>? source, out bool missing)
    {
        missing = source is null;
        return source is null ? [] : [.. source];
    }

    public static ImmutableArray<TOut> ToImmutable<TIn, TOut>(
        IEnumerable<TIn>? source,
        Func<TIn, TOut> convert,
        out bool missing
    )
    {
        missing = source is null;
        return source is null ? [] : [.. source.Select(convert)];
    }

    /// <summary>
    /// Copies the dictionary in its enumeration order, which for a <see cref="Dictionary{TKey,TValue}"/> that is only
    /// added to, like a deserialized one, is the order of the file that the legacy type serializes in.
    /// </summary>
    public static ImmutableOrderedDictionary<TKey, TValue> ToImmutable<TKey, TValue>(
        Dictionary<TKey, TValue>? source,
        out bool missing
    )
        where TKey : notnull
    {
        missing = source is null;
        return source?.ToImmutableOrderedDictionary() ?? ImmutableOrderedDictionary<TKey, TValue>.Empty;
    }

    public static List<T>? ToList<T>(ImmutableArray<T> items, bool missing) => missing ? null : [.. items];

    public static List<TOut>? ToList<TIn, TOut>(ImmutableArray<TIn> items, bool missing, Func<TIn, TOut> convert) =>
        missing ? null : [.. items.Select(convert)];

    public static T[]? ToArray<T>(ImmutableArray<T> items, bool missing) => missing ? null : [.. items];

    public static Dictionary<TKey, TValue>? ToDictionary<TKey, TValue>(
        ImmutableOrderedDictionary<TKey, TValue> items,
        bool missing
    )
        where TKey : notnull => missing ? null : items.ToDictionary();

    public static TDictionary? ToDictionary<TDictionary, TKey, TValue>(
        ImmutableOrderedDictionary<TKey, TValue> items,
        bool missing
    )
        where TDictionary : Dictionary<TKey, TValue>, new()
        where TKey : notnull
    {
        if (missing)
        {
            return null;
        }

        var result = new TDictionary();
        foreach (var (key, value) in items)
        {
            result.Add(key, value);
        }

        return result;
    }
}
