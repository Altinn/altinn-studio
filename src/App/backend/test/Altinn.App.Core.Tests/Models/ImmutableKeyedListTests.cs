using System.Collections.Immutable;
using Altinn.App.Core.Models.Immutable;
using Altinn.App.Core.Models.Immutable.Utils;

namespace Altinn.App.Core.Tests.Models;

public class ImmutableKeyedListTests
{
    public sealed record Item(string Id, int Value);

    private static readonly ImmutableKeyedList<string, Item> _list = ImmutableKeyedList.Create(
        [new Item("c", 3), new Item("a", 1), new Item("b", 2)],
        item => item.Id,
        StringComparer.Ordinal
    );

    [Fact]
    public void Enumerates_the_items_in_order()
    {
        Assert.Equal([3, 1, 2], _list.Select(item => item.Value));
        Assert.Equal([3, 1, 2], ((IEnumerable<Item>)_list).Select(item => item.Value));
        Assert.Equal<string>(["c", "a", "b"], _list.Keys);
        Assert.Equal(1, _list[1].Value);
        Assert.Equal(1, ((IReadOnlyList<Item>)_list)[1].Value);
        Assert.Equal(3, _list.Count);
    }

    [Fact]
    public void Looks_up_items_by_key()
    {
        Assert.Equal(1, _list["a"].Value);
        Assert.True(_list.ContainsKey("b"));
        Assert.True(_list.Contains("b"));
        Assert.False(_list.ContainsKey("A"));
        Assert.True(_list.TryGetValue("c", out var item));
        Assert.Equal(3, item.Value);
        Assert.False(_list.TryGetValue("d", out _));
        Assert.Throws<KeyNotFoundException>(() => _list["d"]);
        Assert.Equal(2, _list.IndexOf("b"));
    }

    [Fact]
    public void Uses_the_key_comparer()
    {
        var list = ImmutableKeyedList.Create([new Item("Nb", 1)], item => item.Id, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(1, list["nb"].Value);
        Assert.Throws<ArgumentException>(() =>
            ImmutableKeyedList.Create(
                [new Item("nb", 1), new Item("NB", 2)],
                item => item.Id,
                StringComparer.OrdinalIgnoreCase
            )
        );
    }

    [Fact]
    public void Rejects_duplicate_and_null_keys_null_items_and_a_default_array()
    {
        Assert.Throws<ArgumentException>(() =>
            ImmutableKeyedList.Create([new Item("a", 1), new Item("a", 2)], item => item.Id)
        );
        Assert.Throws<ArgumentNullException>(() => ImmutableKeyedList.Create([new Item(null!, 1)], item => item.Id));
        Assert.Throws<ArgumentNullException>(() => ImmutableKeyedList.Create([(Item)null!], item => item.Id));
        Assert.Throws<ArgumentException>(() =>
            ImmutableKeyedList.Create(default(ImmutableArray<Item>), item => item.Id)
        );
    }

    [Fact]
    public void Add_appends_and_throws_on_a_key_the_list_has()
    {
        var added = _list.Add(new Item("d", 4));

        Assert.Equal<string>(["c", "a", "b", "d"], added.Keys);
        Assert.Equal<string>(["c", "a", "b"], _list.Keys);
        Assert.Throws<ArgumentException>(() => _list.Add(new Item("a", 1)));
        Assert.Equal<string>(["c", "a", "b", "d", "e"], _list.AddRange([new Item("d", 4), new Item("e", 5)]).Keys);
    }

    [Fact]
    public void SetItem_replaces_in_place_or_appends()
    {
        var replaced = _list.SetItem(new Item("a", 10));
        var appended = _list.SetItem(new Item("d", 4));

        Assert.Equal<string>(["c", "a", "b"], replaced.Keys);
        Assert.Equal(10, replaced["a"].Value);
        Assert.Equal(1, _list["a"].Value);
        Assert.Equal<string>(["c", "a", "b", "d"], appended.Keys);
    }

    [Fact]
    public void Remove_keeps_the_order_of_the_others()
    {
        Assert.Equal<string>(["c", "b"], _list.Remove("a").Keys);
        Assert.Equal<string>(["b"], _list.RemoveRange(["a", "c", "x"]).Keys);
        Assert.Empty(_list.Clear());
    }

    [Fact]
    public void A_change_that_changes_nothing_returns_the_same_list()
    {
        Assert.Same(_list, _list.SetItem(_list["a"]));
        Assert.Same(_list, _list.SetItem(new Item("a", 1)));
        Assert.Same(_list, _list.Remove("x"));
        Assert.Same(_list, _list.RemoveRange(["x", "y"]));
        var empty = _list.Clear();
        Assert.Same(empty, empty.Clear());
    }

    [Fact]
    public void Changes_keep_the_key_selector_and_comparer()
    {
        var list = ImmutableKeyedList.Create([new Item("a", 1)], item => item.Id, StringComparer.OrdinalIgnoreCase);

        foreach (
            var changed in new[]
            {
                list.Add(new Item("b", 2)),
                list.SetItem(new Item("A", 3)),
                list.Remove("a"),
                list.Clear(),
            }
        )
        {
            Assert.Same(list.KeyComparer, changed.KeyComparer);
            Assert.Same(list.KeySelector, changed.KeySelector);
        }
        Assert.Throws<ArgumentException>(() => list.Add(new Item("A", 4)));
    }

    [Fact]
    public void Equal_lists_have_equal_items_in_the_same_order()
    {
        var same = ImmutableKeyedList.Create([new Item("c", 3), new Item("a", 1), new Item("b", 2)], item => item.Id);
        var reordered = ImmutableKeyedList.Create(
            [new Item("a", 1), new Item("c", 3), new Item("b", 2)],
            item => item.Id
        );

        Assert.Equal(_list, same);
        Assert.Equal(_list.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(_list, reordered);
    }

    [Fact]
    public void System_Text_Json_writes_and_reads_an_array_of_the_items()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(_list);

        Assert.Equal("""[{"Id":"c","Value":3},{"Id":"a","Value":1},{"Id":"b","Value":2}]""", json);
        var read = System.Text.Json.JsonSerializer.Deserialize<ImmutableKeyedList<string, Item>>(json)!;
        Assert.Equal(_list, read);
        Assert.Equal(1, read["a"].Value);
        Assert.Throws<System.Text.Json.JsonException>(() =>
            System.Text.Json.JsonSerializer.Deserialize<ImmutableKeyedList<string, Item>>(
                """[{"Id":"a","Value":1},{"Id":"a","Value":2}]"""
            )
        );
    }

    [Fact]
    public void Newtonsoft_writes_and_reads_an_array_of_the_items()
    {
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(_list);

        Assert.Equal("""[{"Id":"c","Value":3},{"Id":"a","Value":1},{"Id":"b","Value":2}]""", json);
        var read = Newtonsoft.Json.JsonConvert.DeserializeObject<ImmutableKeyedList<string, Item>>(json)!;
        Assert.Equal(_list, read);
        Assert.Equal(1, read["a"].Value);
    }
}
