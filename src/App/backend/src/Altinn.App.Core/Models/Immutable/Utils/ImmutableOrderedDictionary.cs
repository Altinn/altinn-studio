using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.App.Core.Models.Immutable.Utils;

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
/// threads. Like <see cref="ImmutableArray{T}"/>, a change such as <see cref="SetItem"/> returns a new dictionary and
/// leaves this one as it is, or returns this one when it changes nothing, and keeps <see cref="KeyComparer"/>.
/// System.Text.Json and Newtonsoft.Json read and write it as a JSON object.
/// </summary>
/// <typeparam name="TKey">The type of the keys</typeparam>
/// <typeparam name="TValue">The type of the values</typeparam>
[System.Text.Json.Serialization.JsonConverter(typeof(ImmutableOrderedDictionaryJsonConverterFactory))]
[Newtonsoft.Json.JsonConverter(typeof(ImmutableOrderedDictionaryNewtonsoftConverter))]
public sealed class ImmutableOrderedDictionary<TKey, TValue>
    : IImmutableDictionary<TKey, TValue>,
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

    /// <summary>
    /// Adds an entry at the end.
    /// </summary>
    /// <returns>This dictionary when it has the entry already, otherwise a new one with it.</returns>
    /// <exception cref="ArgumentException">The dictionary has the key with another value.</exception>
    public ImmutableOrderedDictionary<TKey, TValue> Add(TKey key, TValue value)
    {
        int index = IndexOf(key);
        if (index < 0)
        {
            return WithItems(_items.Add(KeyValuePair.Create(key, value)));
        }

        return EqualityComparer<TValue>.Default.Equals(_items[index].Value, value)
            ? this
            : throw new ArgumentException($"An entry with the key '{key}' has another value.", nameof(key));
    }

    /// <summary>
    /// Adds entries at the end, in order, as <see cref="Add"/> does.
    /// </summary>
    /// <exception cref="ArgumentException">The dictionary, or an earlier entry, has a key with another value.</exception>
    public ImmutableOrderedDictionary<TKey, TValue> AddRange(IEnumerable<KeyValuePair<TKey, TValue>> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        var result = this;
        foreach (var (key, value) in pairs)
        {
            result = result.Add(key, value);
        }

        return result;
    }

    /// <summary>
    /// Sets the value of a key, where the key is, or adds it at the end when the dictionary does not have it.
    /// </summary>
    /// <returns>This dictionary when the key has the value already, otherwise a new one.</returns>
    public ImmutableOrderedDictionary<TKey, TValue> SetItem(TKey key, TValue value)
    {
        int index = IndexOf(key);
        if (index < 0)
        {
            return WithItems(_items.Add(KeyValuePair.Create(key, value)));
        }

        return EqualityComparer<TValue>.Default.Equals(_items[index].Value, value)
            ? this
            : WithItems(_items.SetItem(index, KeyValuePair.Create(_items[index].Key, value)));
    }

    /// <summary>
    /// Sets the values of keys, in order, as <see cref="SetItem"/> does.
    /// </summary>
    public ImmutableOrderedDictionary<TKey, TValue> SetItems(IEnumerable<KeyValuePair<TKey, TValue>> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = this;
        foreach (var (key, value) in items)
        {
            result = result.SetItem(key, value);
        }

        return result;
    }

    /// <summary>
    /// Removes a key, keeping the order of the other entries.
    /// </summary>
    /// <returns>This dictionary when it does not have the key, otherwise a new one without it.</returns>
    public ImmutableOrderedDictionary<TKey, TValue> Remove(TKey key)
    {
        int index = IndexOf(key);
        return index < 0 ? this : WithItems(_items.RemoveAt(index));
    }

    /// <summary>
    /// Removes keys, keeping the order of the other entries.
    /// </summary>
    /// <returns>This dictionary when it has none of the keys, otherwise a new one without them.</returns>
    public ImmutableOrderedDictionary<TKey, TValue> RemoveRange(IEnumerable<TKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var result = this;
        foreach (var key in keys)
        {
            result = result.Remove(key);
        }

        return result;
    }

    /// <summary>
    /// An empty dictionary with the same <see cref="KeyComparer"/>.
    /// </summary>
    public ImmutableOrderedDictionary<TKey, TValue> Clear() => IsEmpty ? this : WithItems([]);

    /// <summary>
    /// Whether the dictionary has the key with the value, comparing values with
    /// <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    public bool Contains(KeyValuePair<TKey, TValue> pair) =>
        TryGetValue(pair.Key, out var value) && EqualityComparer<TValue>.Default.Equals(value, pair.Value);

    /// <summary>
    /// Finds the key in the dictionary that <see cref="KeyComparer"/> finds equal to <paramref name="equalKey"/>.
    /// </summary>
    public bool TryGetKey(TKey equalKey, out TKey actualKey)
    {
        int index = IndexOf(equalKey);
        actualKey = index < 0 ? equalKey : _items[index].Key;
        return index >= 0;
    }

    IImmutableDictionary<TKey, TValue> IImmutableDictionary<TKey, TValue>.Add(TKey key, TValue value) =>
        Add(key, value);

    IImmutableDictionary<TKey, TValue> IImmutableDictionary<TKey, TValue>.AddRange(
        IEnumerable<KeyValuePair<TKey, TValue>> pairs
    ) => AddRange(pairs);

    IImmutableDictionary<TKey, TValue> IImmutableDictionary<TKey, TValue>.SetItem(TKey key, TValue value) =>
        SetItem(key, value);

    IImmutableDictionary<TKey, TValue> IImmutableDictionary<TKey, TValue>.SetItems(
        IEnumerable<KeyValuePair<TKey, TValue>> items
    ) => SetItems(items);

    IImmutableDictionary<TKey, TValue> IImmutableDictionary<TKey, TValue>.Remove(TKey key) => Remove(key);

    IImmutableDictionary<TKey, TValue> IImmutableDictionary<TKey, TValue>.RemoveRange(IEnumerable<TKey> keys) =>
        RemoveRange(keys);

    IImmutableDictionary<TKey, TValue> IImmutableDictionary<TKey, TValue>.Clear() => Clear();

    /// <summary>
    /// A dictionary with these entries, whose keys are known to be unique, and the same comparer.
    /// </summary>
    private ImmutableOrderedDictionary<TKey, TValue> WithItems(ImmutableArray<KeyValuePair<TKey, TValue>> items) =>
        items.IsEmpty && ReferenceEquals(KeyComparer, EqualityComparer<TKey>.Default)
            ? Empty
            : new ImmutableOrderedDictionary<TKey, TValue>(items, KeyComparer);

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
