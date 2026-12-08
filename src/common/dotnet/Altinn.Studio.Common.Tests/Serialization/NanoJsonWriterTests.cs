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
        var parsed = JsonValue.Parse(json, JsonReadOptions.Strict);
        Assert.Equal(JsonType.Object, parsed.Type);
    }

    [Fact]
    public void EscapesSpecialAndControlCharacters()
    {
        var writer = new NanoJsonWriter();
        writer.WriteStartObject();
        writer.WriteString("text", "a\"b\\c\bd\fe\nf\rg\th\u0001\u001f");
        writer.WriteEndObject();

        string json = writer.ToString();

        Assert.Equal("{\"text\":\"a\\\"b\\\\c\\bd\\fe\\nf\\rg\\th\\u0001\\u001f\"}", json);
        var parsed = JsonValue.Parse(json, JsonReadOptions.Strict);
        Assert.Equal("a\"b\\c\bd\fe\nf\rg\th\u0001\u001f", parsed.GetProperty("text")!.GetString());
    }
}
