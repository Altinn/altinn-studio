using System;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public sealed class NanoJsonEditTests
{
    [Theory]
    [InlineData("""{"id":"a","x":""}""", """{"id":"a"}""")]
    [InlineData("""{"x": "", "id":"a"}""", """{"id":"a"}""")]
    [InlineData("""{"x":null,}""", """{}""")]
    [InlineData("""{"id":"a"/*,*/, /*:*/ "x":null}""", """{"id":"a"/*,*/ /*:*/ }""")]
    [InlineData("""{"x":/*a*//*b*/""/*,*/, "id":"a"}""", """{/*a*//*b*//*,*/ "id":"a"}""")]
    [InlineData("{\r\n  \"id\":\"a\",\r\n  \"x\":null\r\n}", "{\r\n  \"id\":\"a\"\r\n}")]
    [InlineData("{\n  \"x\": 1,\n  \"id\": \"a\"\n}", "{\n  \"id\": \"a\"\n}")]
    [InlineData("{\"x\":null //,\n,\"id\":\"a\"}", "{ //,\n\"id\":\"a\"}")]
    public void RemovingAPropertyTakesItsCommaAndItsLineAndKeepsComments(string original, string expected) =>
        Assert.Equal(expected, Change(original, (edit, root) => edit.Remove(root, Property(root, "x"))));

    [Theory]
    [InlineData("""{"k":0, "x":1, "y":2}""", """{"k":0 }""")]
    [InlineData("""{"x":1, "y":2, "k":0}""", """{"k":0}""")]
    [InlineData("""{"x":1, "k":0, "y":2}""", """{"k":0 }""")]
    [InlineData("{\n  \"k\": 0,\n  \"x\": 1,\n  \"y\": 2\n}", "{\n  \"k\": 0\n}")]
    [InlineData("""{"x":1,"y":2}""", """{}""")]
    public void RemovingSeveralPropertiesOfAnObjectLeavesTheRestSeparated(string original, string expected) =>
        Assert.Equal(
            expected,
            Change(
                original,
                (edit, root) =>
                {
                    edit.Remove(root, Property(root, "y"));
                    edit.Remove(root, Property(root, "x"));
                }
            )
        );

    [Theory]
    [InlineData("""{"id":"a","x":"v"}""", """{"id":"a","y":[1]}""")]
    [InlineData("""{"id":"a", "x" :/*c*/ "v", "z":2}""", """{"id":"a", "y" :/*c*/ [1], "z":2}""")]
    [InlineData("{\r\n  \"x\": \"v\"\r\n}", "{\r\n  \"y\": [1]\r\n}")]
    public void APropertyAddedTakesThePlaceOfOneRemovedFromTheSameObject(string original, string expected) =>
        Assert.Equal(
            expected,
            Change(
                original,
                (edit, root) =>
                {
                    edit.Add(root, "y", "[1]");
                    edit.Remove(root, Property(root, "x"));
                }
            )
        );

    [Theory]
    [InlineData("""{"a":1}""", """{"a":1,"y":2}""")]
    [InlineData("""{ "a": 1 }""", """{ "a": 1, "y": 2 }""")]
    [InlineData("{\n  \"a\": 1,\n  \"b\": 2\n}", "{\n  \"a\": 1,\n  \"b\": 2,\n  \"y\": 2\n}")]
    [InlineData("{\r\n\t\"a\" : 1\r\n}", "{\r\n\t\"a\" : 1,\r\n\t\"y\" : 2\r\n}")]
    [InlineData("{\n  \"a\": 1, // last\n}", "{\n  \"a\": 1,\n  \"y\": 2, // last\n}")]
    [InlineData("""{"a":1,}""", """{"a":1,"y":2,}""")]
    [InlineData("""{}""", """{"y": 2}""")]
    public void APropertyAddedOtherwiseGoesLastWrittenAsTheOneBeforeIt(string original, string expected) =>
        Assert.Equal(expected, Change(original, (edit, root) => edit.Add(root, "y", "2")));

    [Theory]
    [InlineData("{\"x\": [ \"a\",\n  \"b\" /* last */ ]}", "[\"a\", \"b\"]", "{\"y\": [ \"a\",\n  \"b\" /* last */ ]}")]
    [InlineData("{\"x\": {\"k\" : \"a b\"}}", "{\"k\":\"a b\"}", "{\"y\": {\"k\" : \"a b\"}}")]
    [InlineData("{\"x\": [\"a b\"]}", "[\"ab\"]", "{\"y\": [\"ab\"]}")]
    [InlineData("{\"x\": [\"a\"]}", "[\"a\", \"b\"]", "{\"y\": [\"a\", \"b\"]}")]
    [InlineData("{\"x\":  \"a\\\"b\" }", "\"a\\\"b\"", "{\"y\":  \"a\\\"b\" }")]
    public void AValueThatIsReplacedByWhatItSaysStaysAsItIsWritten(string original, string json, string expected)
    {
        Assert.Equal(
            expected,
            Change(
                original,
                (edit, root) =>
                {
                    edit.Remove(root, Property(root, "x"));
                    edit.Add(root, "y", json);
                }
            )
        );
        Assert.Equal(
            expected.Replace("\"y\"", "\"x\"", StringComparison.Ordinal),
            Change(original, (edit, root) => edit.Replace(root.GetProperty("x"), json))
        );
    }

    [Theory]
    [InlineData("""{"x":{"k":1}}""", """{"y":{"k":1}}""")]
    [InlineData("""{ "a": 1, /* x */ "x" : [ 1 ] }""", """{ "a": 1, /* x */ "y" : [ 1 ] }""")]
    public void ARenamedPropertyKeepsItsValueAndItsPlace(string original, string expected) =>
        Assert.Equal(expected, Change(original, (edit, root) => edit.Rename(root, Property(root, "x"), "y")));

    [Fact]
    public void ARenamedPropertyIsChangedInsideAndBesideItsSiblingsBeingRemoved()
    {
        const string original = "{\n  \"i\": {},\n  \"x\": {\n    \"u\": 1,\n    \"k\": 2\n  }\n}";

        string updated = Change(
            original,
            (edit, root) =>
            {
                NanoJsonValue x = root.GetProperty("x");
                edit.Remove(root, Property(root, "i"));
                edit.Rename(root, Property(root, "x"), "y");
                edit.Remove(x, Property(x, "u"));
                edit.Add(x, "v", "true");
            }
        );

        Assert.Equal("{\n  \"y\": {\n    \"v\": true,\n    \"k\": 2\n  }\n}", updated);
    }

    [Fact]
    public void RenamingAPropertyToItsNameChangesNothing()
    {
        const string original = """{"y":1}""";
        using NanoJsonReader reader = Reader();
        Assert.True(reader.TryRead(original, out NanoJsonValue root, out _));
        var edit = new NanoJsonEdit(original);

        edit.Rename(root, Property(root, "y"), "y");

        Assert.True(edit.IsEmpty);
    }

    [Theory]
    [InlineData("{\n  \"a\": 1\n}", "{\n  \"a\": 1,\n  \"y\": {\n    \"k\": [\n      1\n    ]\n  }\n}")]
    [InlineData(
        "{\r\n\t\"a\": 1\r\n}",
        "{\r\n\t\"a\": 1,\r\n\t\"y\": {\r\n\t  \"k\": [\r\n\t    1\r\n\t  ]\r\n\t}\r\n}"
    )]
    [InlineData("{}", "{\n  \"y\": {\n    \"k\": [\n      1\n    ]\n  }\n}")]
    [InlineData("{ }\n", "{\n  \"y\": {\n    \"k\": [\n      1\n    ]\n  }\n}\n")]
    [InlineData("{ /* c */ }", "{\"y\": {\n  \"k\": [\n    1\n  ]\n} /* c */ }")]
    public void AValueGivenOnSeveralLinesIsIndentedAsTheLineItIsPutOn(string original, string expected) =>
        Assert.Equal(expected, Change(original, (edit, root) => edit.Add(root, "y", "{\n  \"k\": [\n    1\n  ]\n}")));

    [Fact]
    public void AnEmptyObjectGivenAValueOnSeveralLinesIsWrittenOnLinesOfItsOwn()
    {
        const string original = "{\n    \"p\": {},\n    \"q\": null\n}";

        string updated = Change(
            original,
            (edit, root) =>
            {
                edit.Add(root.GetProperty("p"), "y", "{\n  \"k\": 1\n}");
                edit.Replace(root.GetProperty("q"), "{\n  \"k\": 2\n}");
            }
        );

        Assert.Equal(
            "{\n    \"p\": {\n        \"y\": {\n          \"k\": 1\n        }\n    },\n    \"q\": {\n      \"k\": 2\n    }\n}",
            updated
        );
    }

    [Fact]
    public void ChangesToDifferentPlacesAreMadeTogether()
    {
        const string original = """{"a":{"x":1,"keep":true},"b":[1,2],"c":"old"}""";
        string updated = Change(
            original,
            (edit, root) =>
            {
                NanoJsonValue a = root.GetProperty("a");
                edit.Remove(a, Property(a, "x"));
                edit.Add(a, "y", "\"new\"");
                edit.Replace(root.GetProperty("c"), NanoJsonEdit.Quote("né\"w"));
                edit.Add(root, "d", "null");
            }
        );
        Assert.Equal("""{"a":{"y":"new","keep":true},"b":[1,2],"c":"né\"w","d":null}""", updated);
    }

    [Fact]
    public void NoChangeGivesTheSameText()
    {
        const string original = """{"a":1}""";
        var edit = new NanoJsonEdit(original);
        Assert.True(edit.IsEmpty);
        Assert.Same(original, edit.Apply());
    }

    [Fact]
    public void TwoChangesToTheSamePlaceAreRefused()
    {
        const string original = """{"a":{"x":1}}""";
        using NanoJsonReader reader = Reader();
        Assert.True(reader.TryRead(original, out NanoJsonValue root, out _));
        var edit = new NanoJsonEdit(original);
        edit.Remove(root, Property(root, "a"));
        edit.Replace(root.GetProperty("a").GetProperty("x"), "2");
        Assert.Throws<InvalidOperationException>(() => edit.Apply());
    }

    [Theory]
    [InlineData("""[1, 2, 3]""", 0, """[2, 3]""")]
    [InlineData("""[1, 2, 3]""", 1, """[1, 3]""")]
    [InlineData("""[1, 2, 3]""", 2, """[1, 2 ]""")]
    [InlineData("""[{"id":"a"}]""", 0, """[]""")]
    [InlineData("""[1, 2,]""", 1, """[1, ]""")]
    [InlineData(
        "[\n  { \"id\": \"a\" },\n  { \"id\": \"b\" },\n  { \"id\": \"c\" }\n]",
        1,
        "[\n  { \"id\": \"a\" },\n  { \"id\": \"c\" }\n]"
    )]
    [InlineData("[\r\n  { \"id\": \"a\" },\r\n  { \"id\": \"b\" }\r\n]", 1, "[\r\n  { \"id\": \"a\" }\r\n]")]
    [InlineData("[\n  1, // one\n  2 // two\n]", 1, "[\n  1 // one\n  // two\n]")]
    [InlineData("""[1 /* one */, 2]""", 0, """[ /* one */ 2]""")]
    public void RemovingAnItemTakesItsCommaAndItsLineAndKeepsComments(string original, int index, string expected) =>
        Assert.Equal(expected, Change(original, (edit, root) => edit.RemoveItem(root, Item(root, index))));

    [Fact]
    public void RemovingSeveralItemsOfAListLeavesTheRestSeparated()
    {
        const string original = """{"list":[1, 2, 3, 4]}""";

        string updated = Change(
            original,
            (edit, root) =>
            {
                NanoJsonValue list = root.GetProperty("list");
                edit.RemoveItem(list, Item(list, 3));
                edit.RemoveItem(list, Item(list, 0));
            }
        );

        Assert.Equal("""{"list":[2, 3 ]}""", updated);
    }

    [Fact]
    public void AnItemIsRemovedOnlyFromTheListItIsWrittenIn()
    {
        const string original = """{"a":[1],"b":[2]}""";
        using NanoJsonReader reader = Reader();
        Assert.True(reader.TryRead(original, out NanoJsonValue root, out _));
        var edit = new NanoJsonEdit(original);
        NanoJsonValue a = root.GetProperty("a");
        Assert.Throws<ArgumentException>(() => edit.RemoveItem(a, Item(root.GetProperty("b"), 0)));
        Assert.Throws<ArgumentException>(() => edit.RemoveItem(root, Item(a, 0)));
    }

    [Fact]
    public void APropertyIsRemovedOnlyFromTheObjectItIsWrittenIn()
    {
        const string original = """{"a":{"x":1}}""";
        using NanoJsonReader reader = Reader();
        Assert.True(reader.TryRead(original, out NanoJsonValue root, out _));
        var edit = new NanoJsonEdit(original);
        NanoJsonValue a = root.GetProperty("a");
        Assert.Throws<ArgumentException>(() => edit.Remove(root, Property(a, "x")));
        Assert.Throws<ArgumentException>(() => edit.Add(a.GetProperty("x"), "y", "1"));
    }

    [Theory]
    [InlineData("""[]""", """["x", "y"]""")]
    [InlineData("""[ ]""", """["x", "y" ]""")]
    [InlineData("""["a"]""", """["a","x","y"]""")]
    [InlineData("""["a", "b"]""", """["a", "b", "x", "y"]""")]
    [InlineData("[\r\n  \"a\"\r\n]", "[\r\n  \"a\",\r\n  \"x\",\r\n  \"y\"\r\n]")]
    public void AnItemAddedGoesLastWrittenAsTheItemBeforeIt(string original, string expected) =>
        Assert.Equal(
            expected,
            Change(
                original,
                (edit, root) =>
                {
                    edit.AddItem(root, "\"x\"");
                    edit.AddItem(root, "\"y\"");
                }
            )
        );

    [Theory]
    [InlineData("""{"id": "a"}""", """{"id": "a","q": {"p": ["dataModel", "f"], "e": {}}}""")]
    [InlineData(
        "{\n  \"id\": \"a\"\n}",
        "{\n  \"id\": \"a\",\n  \"q\": {\n    \"p\": [\n      \"dataModel\",\n      \"f\"\n    ],\n    \"e\": {}\n  }\n}"
    )]
    [InlineData(
        "{\r\n    \"id\": \"a\"\r\n}",
        "{\r\n    \"id\": \"a\",\r\n    \"q\": {\r\n        \"p\": [\r\n            \"dataModel\",\r\n            \"f\"\r\n        ],\r\n        \"e\": {}\r\n    }\r\n}"
    )]
    public void AValueLaidOutInAnObjectOnLinesOfItsOwnTakesALineForEachMember(string original, string expected) =>
        Assert.Equal(
            expected,
            Change(
                original,
                (edit, root) => edit.Add(root, "q", edit.LaidOutIn(root, """{"p": ["dataModel", "f"], "e": {}}"""))
            )
        );

    [Fact]
    public void AValueStaysOnOneLineInAnObjectWhoseListsAndObjectsMostlyAre()
    {
        const string original =
            "{\n  \"id\": \"a\",\n  \"t\": { \"x\": 1 },\n  \"h\": [\n    \"y\"\n  ],\n  \"m\": { \"a\": \"b\" }\n}";

        Assert.Equal(
            original.Replace("\n}", ",\n  \"q\": {\"p\": [\"dataModel\", \"f\"]}\n}", StringComparison.Ordinal),
            Change(original, (edit, root) => edit.Add(root, "q", edit.LaidOutIn(root, """{"p": ["dataModel", "f"]}""")))
        );
    }

    private static string Change(string json, Action<NanoJsonEdit, NanoJsonValue> change)
    {
        using NanoJsonReader reader = Reader();
        Assert.True(reader.TryRead(json, out NanoJsonValue root, out _));
        var edit = new NanoJsonEdit(json);
        change(edit, root);
        string updated = edit.Apply();
        using NanoJsonReader check = Reader();
        Assert.True(check.TryRead(updated, out _, out _), updated);
        return updated;
    }

    [Theory]
    [InlineData("""{"a":1}""", """{"k": 0,"a":1}""")]
    [InlineData("""{ "a":1}""", """{ "k": 0, "a":1}""")]
    [InlineData("{\n  // a\n  \"a\": 1\n}", "{\n  \"k\": 0,\n  // a\n  \"a\": 1\n}")]
    [InlineData("""{}""", """{"k": 0}""")]
    [InlineData("""{ }""", """{ "k": 0}""")]
    public void AddingAPropertyFirstLaysItOutAsTheOneAfterIt(string original, string expected) =>
        Assert.Equal(expected, Change(original, (edit, root) => edit.AddFirst(root, "k", "0")));

    [Theory]
    [InlineData("""{"a":{"x":1},"b":2}""", """[{"x":1},2]""")]
    [InlineData("{\n  \"a\" : 1,\n  \"b\":\n    2\n}", "[\n  1,\n  2\n]")]
    [InlineData("""{"a": /* c */ 1}""", """[/* c */ 1]""")]
    [InlineData("""{"a":1,}""", """[1,]""")]
    [InlineData("""{}""", """[]""")]
    public void WritingAnObjectAsAListKeepsItsValuesAsWritten(string original, string expected) =>
        Assert.Equal(expected, Change(original, (edit, root) => edit.ToList(root)));

    private static NanoJsonReader Reader() =>
        new(allowTrailingCommas: true, allowComments: true, allowDuplicateKeys: true);

    private static NanoJsonValue Item(NanoJsonValue list, int index)
    {
        foreach (NanoJsonValue item in list.EnumerateArray())
        {
            if (index-- == 0)
            {
                return item;
            }
        }

        throw new ArgumentException("No such item.", nameof(index));
    }

    private static NanoJsonProperty Property(NanoJsonValue container, string name)
    {
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (property.IsPropertyName(name.AsSpan()))
            {
                return property;
            }
        }

        throw new ArgumentException($"No property '{name}'.", nameof(name));
    }
}
