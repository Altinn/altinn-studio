using System.Collections.Immutable;
using Altinn.App.Core.Internal.App;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// Copies the collections of the application metadata between the legacy types and their immutable mirrors. A mirror
/// has a missing collection as an empty one, and the legacy copy gets an empty one back, since readers treat null and
/// empty alike. The few collections where null means something else are nullable in the mirror and copied with the
/// <c>Nullable</c> methods, so null stays null.
/// </summary>
internal static class MetadataCopy
{
    public static ImmutableArray<T> ToImmutable<T>(IEnumerable<T>? source) => source is null ? [] : [.. source];

    public static ImmutableArray<TOut> ToImmutable<TIn, TOut>(IEnumerable<TIn>? source, Func<TIn, TOut> convert) =>
        source is null ? [] : [.. source.Select(convert)];

    /// <summary>
    /// Copies the dictionary in its enumeration order, which for a <see cref="Dictionary{TKey,TValue}"/> that is only
    /// added to, like a deserialized one, is the order of the file that the legacy type serializes in.
    /// </summary>
    public static ImmutableOrderedDictionary<TKey, TValue> ToImmutable<TKey, TValue>(Dictionary<TKey, TValue>? source)
        where TKey : notnull =>
        source?.ToImmutableOrderedDictionary() ?? ImmutableOrderedDictionary<TKey, TValue>.Empty;

    /// <summary>
    /// Copies a list of entries with ids into a dictionary by id, in the order of the list.
    /// </summary>
    /// <param name="source">The entries, or null when the file has none</param>
    /// <param name="listName">The list's name in the file, for the error message</param>
    /// <param name="getId">Reads an entry's id</param>
    /// <param name="convert">Copies an entry</param>
    /// <exception cref="ApplicationConfigException">An entry is null, has no id, or has the id of an earlier one.
    /// </exception>
    public static ImmutableOrderedDictionary<string, TOut> ToKeyed<TIn, TOut>(
        IEnumerable<TIn?>? source,
        string listName,
        Func<TIn, string?> getId,
        Func<TIn, TOut> convert
    )
        where TIn : class
    {
        if (source is null)
        {
            return ImmutableOrderedDictionary<string, TOut>.Empty;
        }

        var entries = new List<KeyValuePair<string, TOut>>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (var item in source)
        {
            if (item is null)
            {
                throw new ApplicationConfigException($"{listName}[{index}] is null.");
            }

            string id = getId(item) ?? throw new ApplicationConfigException($"{listName}[{index}] has no id.");
            if (!ids.Add(id))
            {
                throw new ApplicationConfigException(
                    $"{listName}[{index}] has the id '{id}', which an earlier entry in {listName} has too."
                );
            }

            entries.Add(KeyValuePair.Create(id, convert(item)));
            index++;
        }

        return ImmutableOrderedDictionary.CreateRange(entries);
    }

    /// <summary>
    /// Copies a list where null means something else than empty, so null stays null.
    /// </summary>
    public static ImmutableArray<T>? ToNullableImmutable<T>(IEnumerable<T>? source) =>
        source is null ? null : [.. source];

    /// <summary>
    /// Copies back a list where null means something else than empty, so null stays null.
    /// </summary>
    public static List<T>? ToNullableList<T>(ImmutableArray<T>? items) => items is { } values ? [.. values] : null;

    public static List<T> ToList<T>(ImmutableArray<T> items) => [.. items];

    public static List<TOut> ToList<TIn, TOut>(ImmutableArray<TIn> items, Func<TIn, TOut> convert) =>
        [.. items.Select(convert)];

    public static T[] ToArray<T>(ImmutableArray<T> items) => [.. items];

    public static Dictionary<TKey, TValue> ToDictionary<TKey, TValue>(ImmutableOrderedDictionary<TKey, TValue> items)
        where TKey : notnull => items.ToDictionary();

    public static TDictionary ToDictionary<TDictionary, TKey, TValue>(ImmutableOrderedDictionary<TKey, TValue> items)
        where TDictionary : Dictionary<TKey, TValue>, new()
        where TKey : notnull
    {
        var result = new TDictionary();
        foreach (var (key, value) in items)
        {
            result.Add(key, value);
        }

        return result;
    }
}
