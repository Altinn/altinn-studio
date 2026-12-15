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

    private static NanoJsonReader Reader() =>
        new(allowTrailingCommas: true, allowComments: true, allowDuplicateKeys: true);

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
