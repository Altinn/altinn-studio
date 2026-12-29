using System.Collections.Immutable;
using Altinn.App.Core.Models.Immutable;
using Altinn.App.Core.Models.Immutable.Utils;
using Newtonsoft.Json;

namespace Altinn.App.Core.Tests.Models;

public class ImmutableOrderedDictionaryTests
{
    private static readonly ImmutableOrderedDictionary<string, int> _dictionary =
        ImmutableOrderedDictionary.CreateRange([
            KeyValuePair.Create("c", 3),
            KeyValuePair.Create("a", 1),
            KeyValuePair.Create("b", 2),
        ]);

    [Fact]
    public void Enumerates_in_insertion_order()
    {
        Assert.Equal<string>(["c", "a", "b"], _dictionary.Keys);
        Assert.Equal<int>([3, 1, 2], _dictionary.Values);
        Assert.Equal(["c", "a", "b"], _dictionary.Select(p => p.Key));
        Assert.Equal(["c", "a", "b"], ((IEnumerable<KeyValuePair<string, int>>)_dictionary).Select(p => p.Key));
        Assert.Equal(["c", "a", "b"], ((IReadOnlyDictionary<string, int>)_dictionary).Keys);
        Assert.Equal(3, _dictionary.Count);
    }

    [Fact]
    public void Looks_up_keys()
    {
        Assert.Equal(1, _dictionary["a"]);
        Assert.True(_dictionary.ContainsKey("b"));
        Assert.False(_dictionary.ContainsKey("A"));
        Assert.True(_dictionary.TryGetValue("c", out var value));
        Assert.Equal(3, value);
        Assert.False(_dictionary.TryGetValue("d", out _));
        Assert.Throws<KeyNotFoundException>(() => _dictionary["d"]);
    }

    [Fact]
    public void Uses_the_key_comparer()
    {
        var dictionary = ImmutableOrderedDictionary.CreateRange(
            [KeyValuePair.Create("Nb", "Tittel")],
            StringComparer.OrdinalIgnoreCase
        );

        Assert.Equal("Tittel", dictionary["nb"]);
        Assert.Same(StringComparer.OrdinalIgnoreCase, dictionary.KeyComparer);
        Assert.Throws<ArgumentException>(() =>
            ImmutableOrderedDictionary.CreateRange(
                [KeyValuePair.Create("nb", "a"), KeyValuePair.Create("NB", "b")],
                StringComparer.OrdinalIgnoreCase
            )
        );
    }

    [Fact]
    public void Rejects_duplicate_keys_and_a_default_array()
    {
        Assert.Throws<ArgumentException>(() =>
            ImmutableOrderedDictionary.CreateRange([KeyValuePair.Create("a", 1), KeyValuePair.Create("a", 2)])
        );
        Assert.Throws<ArgumentException>(() =>
            ImmutableOrderedDictionary.Create(default(ImmutableArray<KeyValuePair<string, int>>))
        );
        Assert.Throws<ArgumentException>(() =>
            ImmutableOrderedDictionary.CreateRange(default(ImmutableArray<KeyValuePair<string, int>>))
        );
    }

    [Fact]
    public void Copies_its_source()
    {
        var source = new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 };
        var dictionary = source.ToImmutableOrderedDictionary();

        source["c"] = 3;
        var copy = dictionary.ToDictionary();
        copy.Clear();

        Assert.Equal<string>(["b", "a"], dictionary.Keys);
    }

    [Fact]
    public void Empty_is_empty_and_shared()
    {
        Assert.Empty(ImmutableOrderedDictionary<string, int>.Empty);
        Assert.True(ImmutableOrderedDictionary<string, int>.Empty.IsEmpty);
        Assert.Same(
            ImmutableOrderedDictionary<string, int>.Empty,
            ImmutableOrderedDictionary.CreateRange<string, int>([])
        );
        Assert.False(ImmutableOrderedDictionary<string, int>.Empty.Keys.IsDefault);
    }

    [Fact]
    public void Equality_compares_entries_in_order()
    {
        var same = ImmutableOrderedDictionary.CreateRange([
            KeyValuePair.Create("c", 3),
            KeyValuePair.Create("a", 1),
            KeyValuePair.Create("b", 2),
        ]);
        var reordered = ImmutableOrderedDictionary.CreateRange([
            KeyValuePair.Create("a", 1),
            KeyValuePair.Create("b", 2),
            KeyValuePair.Create("c", 3),
        ]);

        Assert.Equal(_dictionary, same);
        Assert.Equal(_dictionary.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(_dictionary, reordered);
        Assert.False(_dictionary.Equals(null));
    }

    [Fact]
    public void System_Text_Json_reads_and_writes_it_as_an_object_in_order()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(_dictionary);
        Assert.Equal("""{"c":3,"a":1,"b":2}""", json);

        var read = System.Text.Json.JsonSerializer.Deserialize<ImmutableOrderedDictionary<string, int>>(json);
        Assert.Equal(_dictionary, read);

        var holder = System.Text.Json.JsonSerializer.Deserialize<Holder>("""{"Values":{"x":1,"y":null}}""");
        Assert.Equal<string>(["x", "y"], holder!.Values!.Keys);
        Assert.Equal("""{"Values":{"x":1,"y":null}}""", System.Text.Json.JsonSerializer.Serialize(holder));
    }

    [Fact]
    public void Newtonsoft_reads_and_writes_it_as_an_object_in_order()
    {
        var json = JsonConvert.SerializeObject(_dictionary);
        Assert.Equal("""{"c":3,"a":1,"b":2}""", json);

        var read = JsonConvert.DeserializeObject<ImmutableOrderedDictionary<string, int>>(json);
        Assert.Equal(_dictionary, read);

        var holder = JsonConvert.DeserializeObject<Holder>("""{"Values":{"x":1,"y":null}}""");
        Assert.Equal<string>(["x", "y"], holder!.Values!.Keys);
        Assert.Equal("""{"Values":{"x":1,"y":null}}""", JsonConvert.SerializeObject(holder));
        Assert.Equal("""{"Values":null}""", JsonConvert.SerializeObject(new Holder()));
    }

    [Fact]
    public void Add_SetItem_And_Remove_Return_A_New_Dictionary_In_Order()
    {
        var added = _dictionary.Add("d", 4);
        var set = added.SetItem("a", 10).SetItem("e", 5);
        var removed = set.Remove("c").RemoveRange(["e", "missing"]);

        Assert.Equal<string>(["c", "a", "b", "d"], added.Keys);
        Assert.Equal<string>(["c", "a", "b", "d", "e"], set.Keys);
        Assert.Equal(10, set["a"]);
        Assert.Equal<string>(["a", "b", "d"], removed.Keys);
        Assert.Equal<string>(["c", "a", "b"], _dictionary.Keys);
        Assert.Equal(1, _dictionary["a"]);
        Assert.Equal<string>(["c", "a", "b", "x"], _dictionary.SetItems([KeyValuePair.Create("x", 0)]).Keys);
        Assert.Equal<string>(["c", "a", "b", "x"], _dictionary.AddRange([KeyValuePair.Create("x", 0)]).Keys);
        Assert.True(_dictionary.Contains(KeyValuePair.Create("a", 1)));
        Assert.False(_dictionary.Contains(KeyValuePair.Create("a", 2)));
    }

    [Fact]
    public void A_Change_That_Changes_Nothing_Returns_The_Same_Instance()
    {
        Assert.Same(_dictionary, _dictionary.Add("a", 1));
        Assert.Same(_dictionary, _dictionary.SetItem("a", 1));
        Assert.Same(_dictionary, _dictionary.Remove("missing"));
        Assert.Same(_dictionary, _dictionary.RemoveRange([]));
        Assert.Same(ImmutableOrderedDictionary<string, int>.Empty, _dictionary.Clear());
        Assert.Same(
            ImmutableOrderedDictionary<string, int>.Empty,
            ImmutableOrderedDictionary<string, int>.Empty.Clear()
        );
    }

    [Fact]
    public void Add_Throws_For_A_Key_With_Another_Value()
    {
        Assert.Throws<ArgumentException>(() => _dictionary.Add("a", 2));
        Assert.Throws<ArgumentException>(() => ((IImmutableDictionary<string, int>)_dictionary).Add("a", 2));
    }

    [Fact]
    public void Changes_Keep_The_Key_Comparer()
    {
        var dictionary = ImmutableOrderedDictionary.CreateRange(
            [KeyValuePair.Create("Nb", "Tittel")],
            StringComparer.OrdinalIgnoreCase
        );

        var set = dictionary.SetItem("nb", "Endret");
        var cleared = dictionary.Clear();

        Assert.Equal<string>(["Nb"], set.Keys);
        Assert.Equal("Endret", set["NB"]);
        Assert.Same(StringComparer.OrdinalIgnoreCase, set.Add("en", "Title").KeyComparer);
        Assert.Same(StringComparer.OrdinalIgnoreCase, cleared.KeyComparer);
        Assert.Empty(cleared);
        Assert.True(dictionary.TryGetKey("NB", out var actual));
        Assert.Equal("Nb", actual);
    }

    private sealed class Holder
    {
        public ImmutableOrderedDictionary<string, int?>? Values { get; init; }
    }
}
