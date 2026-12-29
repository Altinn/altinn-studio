using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// Creates <see cref="ImmutableOrderedDictionary{TKey,TValue}"/> instances.
/// </summary>
public static class ImmutableOrderedDictionary
{
    /// <summary>
    /// Creates a dictionary with the entries of <paramref name="items"/>, in their order.
    /// </summary>
    /// <param name="items">The entries, in the order the dictionary enumerates them</param>
    /// <param name="keyComparer">Compares keys, <see cref="EqualityComparer{T}.Default"/> when null</param>
    /// <exception cref="ArgumentException">Two entries have keys the comparer finds equal.</exception>
    public static ImmutableOrderedDictionary<TKey, TValue> CreateRange<TKey, TValue>(
        IEnumerable<KeyValuePair<TKey, TValue>> items,
        IEqualityComparer<TKey>? keyComparer = null
    )
        where TKey : notnull => ImmutableOrderedDictionary<TKey, TValue>.Create(items, keyComparer);

    /// <summary>
    /// Creates a dictionary backed by <paramref name="items"/>, in their order.
    /// </summary>
    /// <param name="items">The entries, in the order the dictionary enumerates them</param>
    /// <param name="keyComparer">Compares keys, <see cref="EqualityComparer{T}.Default"/> when null</param>
    /// <exception cref="ArgumentException"><paramref name="items"/> is a default array, or two entries have keys the
    /// comparer finds equal.</exception>
    public static ImmutableOrderedDictionary<TKey, TValue> Create<TKey, TValue>(
        ImmutableArray<KeyValuePair<TKey, TValue>> items,
        IEqualityComparer<TKey>? keyComparer = null
    )
        where TKey : notnull
    {
        if (items.IsDefault)
        {
            throw new ArgumentException("The entries are a default ImmutableArray.", nameof(items));
        }

        return ImmutableOrderedDictionary<TKey, TValue>.Create(items, keyComparer);
    }

    /// <summary>
    /// Creates a dictionary with the entries of <paramref name="source"/>, in its enumeration order and with its key
    /// comparer. A <see cref="Dictionary{TKey,TValue}"/> that has only been added to enumerates in insertion order.
    /// </summary>
    public static ImmutableOrderedDictionary<TKey, TValue> ToImmutableOrderedDictionary<TKey, TValue>(
        this Dictionary<TKey, TValue> source
    )
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(source);
        return ImmutableOrderedDictionary<TKey, TValue>.Create(source, source.Comparer);
    }
}

/// <summary>
/// An immutable dictionary that enumerates its entries in the order they were given, which a
/// <see cref="System.Collections.Frozen.FrozenDictionary{TKey,TValue}"/> or an
/// <see cref="ImmutableDictionary{TKey,TValue}"/> does not. Lookups search the entries in order, which suits the
/// small dictionaries of app configuration; it is not meant for large ones. Instances are safe to share between
/// threads. System.Text.Json and Newtonsoft.Json read and write it as a JSON object.
/// </summary>
/// <typeparam name="TKey">The type of the keys</typeparam>
/// <typeparam name="TValue">The type of the values</typeparam>
[System.Text.Json.Serialization.JsonConverter(typeof(ImmutableOrderedDictionaryJsonConverterFactory))]
[Newtonsoft.Json.JsonConverter(typeof(ImmutableOrderedDictionaryNewtonsoftConverter))]
public sealed class ImmutableOrderedDictionary<TKey, TValue>
    : IReadOnlyDictionary<TKey, TValue>,
        IEquatable<ImmutableOrderedDictionary<TKey, TValue>>
    where TKey : notnull
{
    private readonly ImmutableArray<KeyValuePair<TKey, TValue>> _items;

    private ImmutableOrderedDictionary(
        ImmutableArray<KeyValuePair<TKey, TValue>> items,
        IEqualityComparer<TKey> keyComparer
    )
    {
        if (items.IsDefault)
        {
            throw new ArgumentException("The entries are a default ImmutableArray.", nameof(items));
        }

        _items = items;
        KeyComparer = keyComparer;
        Keys = [.. items.Select(item => item.Key)];
        Values = [.. items.Select(item => item.Value)];
    }

    /// <summary>
    /// The empty dictionary with the default key comparer.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1000:Do not declare static members on generic types",
        Justification = "Like ImmutableArray<T>.Empty and ImmutableDictionary<TKey, TValue>.Empty"
    )]
    public static ImmutableOrderedDictionary<TKey, TValue> Empty { get; } = new([], EqualityComparer<TKey>.Default);

    /// <summary>
    /// Compares the keys.
    /// </summary>
    public IEqualityComparer<TKey> KeyComparer { get; }

    /// <summary>
    /// The entries, in order.
    /// </summary>
    public ImmutableArray<KeyValuePair<TKey, TValue>> Items => _items;

    /// <summary>
    /// The keys, in order.
    /// </summary>
    public ImmutableArray<TKey> Keys { get; }

    /// <summary>
    /// The values, in the order of their keys.
    /// </summary>
    public ImmutableArray<TValue> Values { get; }

    /// <inheritdoc />
    public int Count => _items.Length;

    /// <summary>
    /// Whether the dictionary has no entries.
    /// </summary>
    public bool IsEmpty => _items.IsEmpty;

    /// <inheritdoc />
    public TValue this[TKey key] =>
        TryGetValue(key, out var value)
            ? value
            : throw new KeyNotFoundException($"The key '{key}' was not found in the dictionary.");

    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys => Keys;

    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values => Values;

    /// <inheritdoc />
    public bool ContainsKey(TKey key) => IndexOf(key) >= 0;

    /// <inheritdoc />
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        int index = IndexOf(key);
        if (index < 0)
        {
            value = default;
            return false;
        }

        value = _items[index].Value;
        return true;
    }

    /// <summary>
    /// Enumerates the entries in order, without allocating.
    /// </summary>
    public ImmutableArray<KeyValuePair<TKey, TValue>>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() =>
        ((IEnumerable<KeyValuePair<TKey, TValue>>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)_items).GetEnumerator();

    /// <summary>
    /// A new <see cref="Dictionary{TKey,TValue}"/> with the entries, which enumerates them in order until it is
    /// changed.
    /// </summary>
    public Dictionary<TKey, TValue> ToDictionary()
    {
        var result = new Dictionary<TKey, TValue>(_items.Length, KeyComparer);
        foreach (var (key, value) in _items)
        {
            result.Add(key, value);
        }

        return result;
    }

    /// <summary>
    /// Whether <paramref name="other"/> has the same entries in the same order, comparing keys with
    /// <see cref="KeyComparer"/> and values with <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    public bool Equals(ImmutableOrderedDictionary<TKey, TValue>? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || other._items.Length != _items.Length)
        {
            return false;
        }

        for (int i = 0; i < _items.Length; i++)
        {
            if (
                !KeyComparer.Equals(_items[i].Key, other._items[i].Key)
                || !EqualityComparer<TValue>.Default.Equals(_items[i].Value, other._items[i].Value)
            )
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ImmutableOrderedDictionary<TKey, TValue> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var (key, value) in _items)
        {
            hash.Add(key, KeyComparer);
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    internal static ImmutableOrderedDictionary<TKey, TValue> Create(
        IEnumerable<KeyValuePair<TKey, TValue>> items,
        IEqualityComparer<TKey>? keyComparer
    )
    {
        ArgumentNullException.ThrowIfNull(items);
        keyComparer ??= EqualityComparer<TKey>.Default;
        // An ImmutableArray passed as the enumerable is used as it is, so a default one is rejected here
        var entries = items is ImmutableArray<KeyValuePair<TKey, TValue>> array ? array : items.ToImmutableArray();
        if (entries.IsDefault)
        {
            throw new ArgumentException("The entries are a default ImmutableArray.", nameof(items));
        }

        if (entries.IsEmpty && ReferenceEquals(keyComparer, EqualityComparer<TKey>.Default))
        {
            return Empty;
        }

        var seen = new HashSet<TKey>(keyComparer);
        foreach (var (key, _) in entries)
        {
            ArgumentNullException.ThrowIfNull(key, nameof(items));
            if (!seen.Add(key))
            {
                throw new ArgumentException($"An entry with the key '{key}' was given more than once.", nameof(items));
            }
        }

        return new ImmutableOrderedDictionary<TKey, TValue>(entries, keyComparer);
    }

    private int IndexOf(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        for (int i = 0; i < _items.Length; i++)
        {
            if (KeyComparer.Equals(_items[i].Key, key))
            {
                return i;
            }
        }

        return -1;
    }
}
