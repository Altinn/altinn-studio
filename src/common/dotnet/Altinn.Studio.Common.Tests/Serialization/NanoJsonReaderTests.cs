using System;
using System.Collections;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public class NanoJsonReaderTests(ITestOutputHelper output)
{
    [Fact]
    public void Test()
    {
        string json = """
            {
                "number": 1,
                "bigNumber": 233e+10,
                "true": true,
                "false": false,
                "null": null,
                "string": "string",
                "stringWithEscapes": "string with \"escapes\"",
                "stringWithEscapes2": "string with \\\\escapes",
                "stringWithEscapes3": "string with \\\\n",
                "array": [1, 2, 3],
                "array2": [1, 2, 3, "string", true, false, null],
                "object": {
                    "number": 1,
                    "bigNumber": 233e+10,
                    "true": true,
                    "false": false,
                    "null": null,
                    "string": "string",
                    "stringWithEscapes": "string with \"escapes\"",
                    "stringWithEscapes2": "string with \\\\escapes",
                    "stringWithEscapes3": "string with \\\\n",
                    "array": [1, 2, 3],
                    "array2": [1, 2, 3, "string", true, false, null]
                }
            }
            """;

        JsonValue root = JsonValue.Parse(json);
        Assert.Equal(JsonType.Object, root.Type);

        Dictionary<string, object?> expectedValues = new()
        {
            { "number", 1.0 },
            { "bigNumber", 233e+10 },
            { "true", true },
            { "false", false },
            { "null", null },
            { "string", "string" },
            { "stringWithEscapes", "string with \"escapes\"" },
            { "stringWithEscapes2", @"string with \\escapes" },
            { "stringWithEscapes3", @"string with \\n" },
            {
                "array",
                new List<double> { 1, 2, 3 }
            },
            {
                "array2",
                new List<object?> { 1.0, 2.0, 3.0, "string", true, false, null }
            },
            {
                "object",
                new Dictionary<string, object?>
                {
                    { "number", 1.0 },
                    { "bigNumber", 233e+10 },
                    { "true", true },
                    { "false", false },
                    { "null", null },
                    { "string", "string" },
                    { "stringWithEscapes", "string with \"escapes\"" },
                    { "stringWithEscapes2", @"string with \\escapes" },
                    { "stringWithEscapes3", @"string with \\n" },
                    {
                        "array",
                        new List<double> { 1, 2, 3 }
                    },
                    {
                        "array2",
                        new List<object?> { 1.0, 2.0, 3.0, "string", true, false, null }
                    },
                }
            },
        };
        AssertEquivalency(expectedValues, root);
    }

    [Fact]
    public void TestSimple()
    {
        string json = """
            {
                "array": [1, 2, 3],
                "array2": [
                    1,
                    2,
                    3,
                    "string\n\r\b\t\f\\v\u0020",
                    true,
                    {"key": "value"},
                    false,
                    null],
            }
            """;

        JsonValue root = JsonValue.Parse(json);
        Assert.Equal(JsonType.Object, root.Type);

        Dictionary<string, object> expectedValues = new()
        {
            {
                "array",
                new List<double> { 1, 2, 3 }
            },
            {
                "array2",
                new List<object?>
                {
                    1.0,
                    2.0,
                    3.0,
                    "string\n\r\b\t\f\\v\u0020",
                    true,
                    new Dictionary<string, object?>() { { "key", "value" } },
                    false,
                    null,
                }
            },
        };
        AssertEquivalency(expectedValues, root);
    }

    private void AssertEquivalency(object? expectedValue, JsonValue currentValue)
    {
        output.WriteLine("asserting " + expectedValue);
        switch (expectedValue)
        {
            case null:
                Assert.Equal(JsonType.Null, currentValue.Type);
                break;
            case string s:
                Assert.Equal(JsonType.String, currentValue.Type);
                Assert.Equal(s, currentValue.GetString());
                Assert.True(currentValue.StringEquals(s.AsSpan()));
                break;
            case double d:
                Assert.Equal(JsonType.Number, currentValue.Type);
                Assert.Equal(d, currentValue.GetNumber());
                break;
            case bool b:
                Assert.Equal(JsonType.Boolean, currentValue.Type);
                Assert.Equal(b, currentValue.GetBool());
                break;
            case IDictionary dictionary:
                Assert.Equal(JsonType.Object, currentValue.Type);
                using (var propEnumerator = currentValue.GetObjectValues().GetEnumerator())
                {
                    foreach (DictionaryEntry entry in dictionary)
                    {
                        Assert.True(propEnumerator.MoveNext());
                        Assert.Equal(entry.Key, propEnumerator.Current.Key);
                        AssertEquivalency(entry.Value, propEnumerator.Current.Value);
                    }
                    Assert.False(propEnumerator.MoveNext());
                }
                break;
            case ICollection collection:
                Assert.Equal(JsonType.Array, currentValue.Type);
                using (var arrayEnumerator = currentValue.GetArrayValues().GetEnumerator())
                {
                    foreach (var item in collection)
                    {
                        Assert.True(arrayEnumerator.MoveNext());
                        AssertEquivalency(item, arrayEnumerator.Current);
                    }
                    Assert.False(arrayEnumerator.MoveNext());
                }

                break;
            default:
                throw new InvalidOperationException(
                    $"Unexpected value type {expectedValue.GetType()}, assert with only json types"
                );
        }
    }

    [Fact]
    public void TestAppMetadata()
    {
        var applicationMetadata = """
            {
                "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/application/application-metadata.schema.v1.json",
                "id": "ttd/source-generator-test",
                "title": {},
                "org": "ttd",
                "partyTypesAllowed": {},
                "dataTypes": [{
                  "id": "form",
                  "appLogic": {
                      "classRef": "Altinn.App.SourceGenerator.Tests.Skjema"
                  }
                }]
            }

            """;

        JsonValue root = JsonValue.Parse(applicationMetadata);
        Assert.Equal(JsonType.Object, root.Type);
        var expected = new Dictionary<string, object?>()
        {
            {
                "$schema",
                "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/application/application-metadata.schema.v1.json"
            },
            { "id", "ttd/source-generator-test" },
            { "title", new Dictionary<string, object?>() },
            { "org", "ttd" },
            { "partyTypesAllowed", new Dictionary<string, object?>() },
            {
                "dataTypes",
                new List<object?>()
                {
                    new Dictionary<string, object?>()
                    {
                        { "id", "form" },
                        {
                            "appLogic",
                            new Dictionary<string, object?>()
                            {
                                { "classRef", "Altinn.App.SourceGenerator.Tests.Skjema" },
                            }
                        },
                    },
                }
            },
        };
        AssertEquivalency(expected, root);
    }

    [Theory]
    [InlineData("""{"\"}""", 1, 5)]
    [InlineData("""{"b": {},"e":tRue}""", 13, 17)]
    [InlineData("""{"d":4true}""", 6, null)]
    [InlineData("""{"e"4.4.4}""", 4, null)]
    [InlineData("""{ """, 1, 2)]
    [InlineData("""{""", 1, null)]
    public void TestInvalid(string json, int start, int? end)
    {
        var exception = Assert.Throws<NanoJsonException>(() => JsonValue.Parse(json).GetProperty("e"));
        output.WriteLine(exception.Message);
        Assert.Equal(start, exception.StartIndex);
        Assert.Equal(end, exception.EndIndex);
    }

    [Theory]
    [InlineData("""{"e":4.4.4}""", 5, 10)]
    [InlineData("""{"e":4.4e43e}""", 5, 12)]
    public void TestInvalidNumber(string json, int start, int? end)
    {
        var exception = Assert.Throws<NanoJsonException>(() => JsonValue.Parse(json).GetProperty("e")?.GetNumber());
        output.WriteLine(exception.Message);
        Assert.Equal(start, exception.StartIndex);
        Assert.Equal(end, exception.EndIndex);
    }

    [Theory]
    [InlineData("""{"e":"\u234ø"}""", 5, 13)]
    [InlineData("""{"e":"\"}""", 5, 9)]
    [InlineData("""{"e":"\ø"}""", 5, 9)]
    [InlineData("""{"":[2,null,}, "e"}""", 12, null)]
    [InlineData("""{"":[2,null}, "e"}""", 11, null)]
    public void TestInvalidString(string json, int start, int? end)
    {
        var exception = Assert.Throws<NanoJsonException>(() => JsonValue.Parse(json).GetProperty("e")?.GetString());
        output.WriteLine(exception.Message);
        Assert.Equal(start, exception.StartIndex);
        Assert.Equal(end, exception.EndIndex);
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""[null,]""")]
    [InlineData("""{}""")]
    [InlineData("""{"e":null,}""")]
    [InlineData("""null""")]
    [InlineData("""true""")]
    [InlineData("""false""")]
    [InlineData("""234e-23""")]
    public void TestSkipProperties(string skip)
    {
        var value = JsonValue.Parse($$"""{"skip": {{skip}}, "end":"e\bnd"}""");
        var end = value.GetProperty("end");
        Assert.NotNull(end);
        Assert.Equal(JsonType.String, end.Type);
        Assert.Equal("e\bnd", end.GetString());
        Assert.Equal("\"e\\bnd\"", end.ToString());
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("42", 42)]
    [InlineData("-17", -17)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("-2147483648", int.MinValue)]
    public void TryGetInt32_ParsesExactIntegers(string json, int expected)
    {
        var value = JsonValue.Parse(json, JsonReadOptions.Strict);

        Assert.True(value.TryGetInt32(out int actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.5")]
    [InlineData("1e2")]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("\"42\"")]
    [InlineData("true")]
    public void TryGetInt32_RejectsNonIntegersAndOutOfRange(string json)
    {
        var value = JsonValue.Parse(json);

        Assert.False(value.TryGetInt32(out _));
    }

    [Fact]
    public void GetNumber_UsesInvariantCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("nb-NO");
            var value = JsonValue.Parse("4.5");

            Assert.Equal(4.5, value.GetNumber());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("""{"a": 1, "a": 2}""")]
    [InlineData("""{"a": 1,}""")]
    [InlineData("""[1,]""")]
    [InlineData("""{"a": 1} trailing""")]
    [InlineData("""{"a": 01}""")]
    [InlineData("""{"a": 1.}""")]
    [InlineData("""{"a": 1e}""")]
    [InlineData("""{"a": +1}""")]
    [InlineData("{\"a\": \"line1\nline2\"}")]
    [InlineData("{\"bad\tkey\": 1}")]
    public void ParseStrict_RejectsInvalidJson(string json)
    {
        Assert.Throws<NanoJsonException>(() => JsonValue.Parse(json, JsonReadOptions.Strict));
    }

    [Fact]
    public void ParseStrict_EnforcesMaxDepth()
    {
        string deeplyNested = new string('[', 100) + new string(']', 100);

        Assert.Throws<NanoJsonException>(() => JsonValue.Parse(deeplyNested, JsonReadOptions.Strict));
    }
}
