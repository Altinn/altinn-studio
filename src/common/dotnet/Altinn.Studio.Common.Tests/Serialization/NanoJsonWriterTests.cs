using System;
using System.Text.Json;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public sealed class NanoJsonWriterTests
{
    [Fact]
    public void WritesNestedObjectsArraysAndPrimitives()
    {
        var writer = new NanoJsonWriter();
        writer.WriteStartObject();
        writer.WriteString("name", "app");
        writer.WriteNumber("version", 9);
        writer.WriteNumber("large", 3_000_000_000L);
        writer.WriteBoolean("enabled", true);
        writer.WriteBoolean("disabled", false);
        writer.WriteNull("empty");
        writer.WriteStartArray("items");
        writer.WriteStringValue("a");
        writer.WriteNumberValue(1);
        writer.WriteNumberValue(2L);
        writer.WriteBooleanValue(true);
        writer.WriteNullValue();
        writer.WriteStartObject();
        writer.WriteString("nested", "ok");
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteStartObject("sub");
        writer.WriteEndObject();
        writer.WriteEndObject();

        string json = writer.ToString();

        Assert.Equal(
            """{"name":"app","version":9,"large":3000000000,"enabled":true,"disabled":false,"empty":null,"items":["a",1,2,true,null,{"nested":"ok"}],"sub":{}}""",
            json
        );
        using var stj = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, stj.RootElement.ValueKind);
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(json, out NanoJsonValue nano, out _));
        Assert.Equal(NanoJsonType.Object, nano.Type);
    }

    [Fact]
    public void EscapesSpecialAndControlCharactersAndRoundTrips()
    {
        const string tricky = "a\"b\\c\bd\fe\nf\rg\th\u0000\u0001\u001f/æøå😀";
        var writer = new NanoJsonWriter();
        writer.WriteStartObject();
        writer.WriteString("text", tricky);
        writer.WriteEndObject();

        string json = writer.ToString();

        using var stj = JsonDocument.Parse(json);
        Assert.Equal(tricky, stj.RootElement.GetProperty("text").GetString());

        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(json, out NanoJsonValue nano, out _));
        Assert.Equal(tricky, nano.GetProperty("text").GetString());
    }

    [Fact]
    public void HandlesDeepNestingBeyondBitmaskCapacity()
    {
        var writer = new NanoJsonWriter();
        const int depth = 70;
        for (int i = 0; i < depth; i++)
        {
            writer.WriteStartArray();
        }

        writer.WriteNumberValue(1);
        writer.WriteNumberValue(2);

        for (int i = 0; i < depth; i++)
        {
            writer.WriteEndArray();
        }

        string json = writer.ToString();
        Assert.Equal(new string('[', depth) + "1,2" + new string(']', depth), json);
    }

    [Fact]
    public void ClosingWhatIsNotOpen_IsRefusedAndLeavesTheWriterAsItWas()
    {
        var writer = new NanoJsonWriter();
        writer.WriteStartArray();
        Assert.Throws<InvalidOperationException>(writer.WriteEndObject);
        writer.WriteStartObject();
        Assert.Throws<InvalidOperationException>(writer.WriteEndArray);
        writer.WriteEndObject();
        writer.WriteEndArray();
        Assert.Throws<InvalidOperationException>(writer.WriteEndArray);

        Assert.Equal("[{}]", writer.ToString());
    }

    [Fact]
    public void ASecondValueForTheDocument_IsRefused()
    {
        var writer = new NanoJsonWriter();
        writer.WriteNumberValue(1);
        Assert.Throws<InvalidOperationException>(writer.WriteStartArray);
        Assert.Throws<InvalidOperationException>(writer.WriteNullValue);

        Assert.Equal("1", writer.ToString());
    }

    [Fact]
    public void APropertyOutsideAnObjectAndAValueWithoutANameInOne_AreRefused()
    {
        var writer = new NanoJsonWriter();
        Assert.Throws<InvalidOperationException>(() => writer.WriteString("a", "b"));
        writer.WriteStartObject();
        Assert.Throws<InvalidOperationException>(() => writer.WriteStringValue("b"));
        Assert.Throws<InvalidOperationException>(writer.WriteStartObject);
        writer.WriteStartArray("items");
        Assert.Throws<InvalidOperationException>(() => writer.WriteNumber("a", 1));
        writer.WriteNumberValue(1);
        writer.WriteEndArray();
        writer.WriteEndObject();

        Assert.Equal("""{"items":[1]}""", writer.ToString());
    }
}
