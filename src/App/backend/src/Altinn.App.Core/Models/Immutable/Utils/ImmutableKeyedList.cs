using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.App.Core.Models.Immutable.Utils;

/// <summary>
/// Creates <see cref="ImmutableKeyedList{TKey,TValue}"/> instances.
/// </summary>
public static class ImmutableKeyedList
{
    /// <summary>
    /// Creates a list of <paramref name="items"/>, in their order, looked up by the key each item has.
    /// </summary>
    /// <param name="items">The items, in the order the list enumerates them</param>
    /// <param name="keySelector">Reads the key of an item, such as <c>d => d.Id</c></param>
    /// <param name="keyComparer">Compares keys, <see cref="EqualityComparer{T}.Default"/> when null</param>
    /// <exception cref="ArgumentNullException">An item, or its key, is null.</exception>
    /// <exception cref="ArgumentException">Two items have keys the comparer finds equal.</exception>
    public static ImmutableKeyedList<TKey, TValue> Create<TKey, TValue>(
        IEnumerable<TValue> items,
        Func<TValue, TKey> keySelector,
        IEqualityComparer<TKey>? keyComparer = null
    )
        where TKey : notnull => ImmutableKeyedList<TKey, TValue>.Create(items, keySelector, keyComparer);

    /// <summary>
    /// Creates an empty list that looks its items up by the key <paramref name="keySelector"/> reads.
    /// </summary>
    /// <param name="keySelector">Reads the key of an item, such as <c>d => d.Id</c></param>
    /// <param name="keyComparer">Compares keys, <see cref="EqualityComparer{T}.Default"/> when null</param>
    public static ImmutableKeyedList<TKey, TValue> Create<TKey, TValue>(
        Func<TValue, TKey> keySelector,
        IEqualityComparer<TKey>? keyComparer = null
    )
        where TKey : notnull => ImmutableKeyedList<TKey, TValue>.Create([], keySelector, keyComparer);
}

/// <summary>
/// An immutable list whose items each have a unique key, read from the item, such as the data types of the
/// application metadata by their id, like a <see cref="System.Collections.ObjectModel.KeyedCollection{TKey,TItem}"/>.
/// It enumerates the items in the order they were given and finds one by its index or its key. Lookups by key search
/// the items in order, which suits the small lists of app configuration; it is not meant for large ones. Instances are
/// safe to share between threads. Like <see cref="ImmutableArray{T}"/>, a change such as <see cref="SetItem"/> returns
/// a new list and leaves this one as it is, or returns this one when it changes nothing, and keeps
/// <see cref="KeySelector"/> and <see cref="KeyComparer"/>. System.Text.Json and Newtonsoft.Json write it as a JSON
/// array of the items, and read such an array with the item's <c>Id</c> property as the key.
/// </summary>
/// <typeparam name="TKey">The type of the keys</typeparam>
/// <typeparam name="TValue">The type of the items</typeparam>
[System.Text.Json.Serialization.JsonConverter(typeof(ImmutableKeyedListJsonConverterFactory))]
[Newtonsoft.Json.JsonConverter(typeof(ImmutableKeyedListNewtonsoftConverter))]
public sealed class ImmutableKeyedList<TKey, TValue>
    : IReadOnlyList<TValue>,
        IEquatable<ImmutableKeyedList<TKey, TValue>>
    where TKey : notnull
{
    private readonly ImmutableArray<TValue> _items;

    private ImmutableKeyedList(
        ImmutableArray<TValue> items,
        ImmutableArray<TKey> keys,
        Func<TValue, TKey> keySelector,
        IEqualityComparer<TKey> keyComparer
    )
    {
        _items = items;
        Keys = keys;
        KeySelector = keySelector;
        KeyComparer = keyComparer;
    }

    /// <summary>
    /// Reads the key of an item.
    /// </summary>
    public Func<TValue, TKey> KeySelector { get; }

    /// <summary>
    /// Compares the keys.
    /// </summary>
    public IEqualityComparer<TKey> KeyComparer { get; }

    /// <summary>
    /// The items, in order.
    /// </summary>
    public ImmutableArray<TValue> Items => _items;

    /// <summary>
    /// The keys, in the order of their items.
    /// </summary>
    public ImmutableArray<TKey> Keys { get; }

    /// <inheritdoc />
    public int Count => _items.Length;

    /// <summary>
    /// Whether the list has no items.
    /// </summary>
    public bool IsEmpty => _items.IsEmpty;

    /// <summary>
    /// The item at <paramref name="index"/>.
    /// </summary>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is outside the list.</exception>
    public TValue this[int index] => _items[index];

    /// <summary>
    /// The item with <paramref name="key"/>.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No item has the key.</exception>
    public TValue this[TKey key] =>
        TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"No item has the key '{key}'.");

    /// <summary>
    /// Whether an item has <paramref name="key"/>.
    /// </summary>
    public bool ContainsKey(TKey key) => IndexOf(key) >= 0;

    /// <summary>
    /// Whether an item has <paramref name="key"/>, as <see cref="ContainsKey"/>.
    /// </summary>
    public bool Contains(TKey key) => ContainsKey(key);

    /// <summary>
    /// The item with <paramref name="key"/>, when there is one.
    /// </summary>
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        int index = IndexOf(key);
        if (index < 0)
        {
            value = default;
            return false;
        }

        value = _items[index];
        return true;
    }

    /// <summary>
    /// The index of the item with <paramref name="key"/>, or -1 when there is none.
    /// </summary>
    public int IndexOf(TKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        for (int i = 0; i < Keys.Length; i++)
        {
            if (KeyComparer.Equals(Keys[i], key))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Enumerates the items in order, without allocating.
    /// </summary>
    public ImmutableArray<TValue>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() => ((IEnumerable<TValue>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)_items).GetEnumerator();

    /// <summary>
    /// Adds an item at the end.
    /// </summary>
    /// <exception cref="ArgumentNullException">The item, or its key, is null.</exception>
    /// <exception cref="ArgumentException">An item has the key already.</exception>
    public ImmutableKeyedList<TKey, TValue> Add(TValue item)
    {
        var key = KeyOf(item, nameof(item));
        if (IndexOf(key) >= 0)
        {
            throw new ArgumentException($"An item with the key '{key}' is in the list already.", nameof(item));
        }

        return new(_items.Add(item), Keys.Add(key), KeySelector, KeyComparer);
    }

    /// <summary>
    /// Adds items at the end, in order, as <see cref="Add"/> does.
    /// </summary>
    /// <exception cref="ArgumentException">The list, or an earlier item, has the key of an item.</exception>
    public ImmutableKeyedList<TKey, TValue> AddRange(IEnumerable<TValue> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = this;
        foreach (var item in items)
        {
            result = result.Add(item);
        }

        return result;
    }

    /// <summary>
    /// Replaces the item with the key of <paramref name="item"/>, where it is, or adds the item at the end when the
    /// list has no item with its key.
    /// </summary>
    /// <returns>This list when it has the item already, otherwise a new one.</returns>
    /// <exception cref="ArgumentNullException">The item, or its key, is null.</exception>
    public ImmutableKeyedList<TKey, TValue> SetItem(TValue item)
    {
        var key = KeyOf(item, nameof(item));
        int index = IndexOf(key);
        if (index < 0)
        {
            return new(_items.Add(item), Keys.Add(key), KeySelector, KeyComparer);
        }

        return EqualityComparer<TValue>.Default.Equals(_items[index], item)
            ? this
            : new(_items.SetItem(index, item), Keys, KeySelector, KeyComparer);
    }

    /// <summary>
    /// Removes the item with <paramref name="key"/>, keeping the order of the others.
    /// </summary>
    /// <returns>This list when no item has the key, otherwise a new one without it.</returns>
    public ImmutableKeyedList<TKey, TValue> Remove(TKey key)
    {
        int index = IndexOf(key);
        return index < 0 ? this : new(_items.RemoveAt(index), Keys.RemoveAt(index), KeySelector, KeyComparer);
    }

    /// <summary>
    /// Removes the items with the keys, keeping the order of the others.
    /// </summary>
    /// <returns>This list when no item has any of the keys, otherwise a new one without them.</returns>
    public ImmutableKeyedList<TKey, TValue> RemoveRange(IEnumerable<TKey> keys)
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
    /// An empty list with the same <see cref="KeySelector"/> and <see cref="KeyComparer"/>.
    /// </summary>
    public ImmutableKeyedList<TKey, TValue> Clear() => IsEmpty ? this : new([], [], KeySelector, KeyComparer);

    /// <summary>
    /// Whether <paramref name="other"/> has the same items in the same order, comparing them with
    /// <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    public bool Equals(ImmutableKeyedList<TKey, TValue>? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return other is not null && _items.AsSpan().SequenceEqual(other._items.AsSpan());
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ImmutableKeyedList<TKey, TValue> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }

    private TKey KeyOf(TValue item, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(item, parameterName);
        return KeySelector(item)
            ?? throw new ArgumentNullException(parameterName, "The key of an item in an ImmutableKeyedList is null.");
    }

    internal static ImmutableKeyedList<TKey, TValue> Create(
        IEnumerable<TValue> items,
        Func<TValue, TKey> keySelector,
        IEqualityComparer<TKey>? keyComparer
    )
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(keySelector);
        keyComparer ??= EqualityComparer<TKey>.Default;
        // An ImmutableArray passed as the enumerable is used as it is, so a default one is rejected here
        var values = items is ImmutableArray<TValue> array ? array : items.ToImmutableArray();
        if (values.IsDefault)
        {
            throw new ArgumentException("The items are a default ImmutableArray.", nameof(items));
        }

        var keys = ImmutableArray.CreateBuilder<TKey>(values.Length);
        var seen = new HashSet<TKey>(keyComparer);
        foreach (var value in values)
        {
            ArgumentNullException.ThrowIfNull(value, nameof(items));
            var key =
                keySelector(value)
                ?? throw new ArgumentNullException(
                    nameof(items),
                    "The key of an item in an ImmutableKeyedList is null."
                );
            if (!seen.Add(key))
            {
                throw new ArgumentException($"An item with the key '{key}' was given more than once.", nameof(items));
            }

            keys.Add(key);
        }

        return new ImmutableKeyedList<TKey, TValue>(values, keys.MoveToImmutable(), keySelector, keyComparer);
    }
}
