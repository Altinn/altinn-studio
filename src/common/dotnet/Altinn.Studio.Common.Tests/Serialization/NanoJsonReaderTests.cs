using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Serialization;

using Assert = Xunit.Assert;

public class NanoJsonReaderTests
{
    // As built for netstandard2.0 the reader parses a double from a string, since double.TryParse takes no span there.
    private static readonly bool _aDoubleIsParsedFromAString =
        typeof(NanoJsonReader)
            .Assembly.GetCustomAttribute<TargetFrameworkAttribute>()
            ?.FrameworkName.StartsWith(".NETStandard", StringComparison.Ordinal) == true;

    private const string Metadata = """
        {
          "id": "ttd/sample",
          "org": "ttd",
          "title": { "nb": "S\u00f8knad \"A\"\n" },
          "dataTypes": [
            { "id": "form-1", "maxCount": 1, "appLogic": { "classRef": "App.Model1" }, "allowedContentTypes": ["application/xml"] },
            { "id": "form-2", "maxCount": 0, "appLogic": { "classRef": "App.Model2" }, "allowedContentTypes": [] },
            { "id": "ref-data", "maxSize": 25.5, "enablePdfCreation": false, "taskId": null }
          ],
          "onEntry": { "show": "stateless" },
          "preventInstanceDeletionForDays": -1e2
        }
        """;

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("1234567890")]
    [InlineData("-12.34e-5")]
    [InlineData("1E+2")]
    [InlineData("\"\"")]
    [InlineData(" \t\r\n[ 1 , 2 ]\r\n")]
    [InlineData("\"hello\\n\\t\\\"\\\\\\/\\b\\f\\r\\u0041\\uD83D\\uDE00\\u0000\"")]
    [InlineData("""{"a":[1,true,false,null,"x",{"nested":[-1,0.5,1e10]}],"b":{}}""")]
    [InlineData("""{"a":1,"A":3}""")]
    [InlineData("""{"k\u0065y":"value","":[[],[[]],{}]}""")]
    public void ValidJson_ReadsAsSystemTextJsonDoes(string json)
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(json, out NanoJsonValue root, out NanoReadError error), error.ToString());
        Assert.Equal(NanoReadErrorKind.None, error.Kind);

        using var expected = JsonDocument.Parse(json);
        AssertSame(expected.RootElement, root);
    }

    [Fact]
    public void RealisticDocument_ReadsAsSystemTextJsonDoes()
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(Metadata, out NanoJsonValue root, out _));

        using var expected = JsonDocument.Parse(Metadata);
        AssertSame(expected.RootElement, root);
    }

    [Theory]
    [InlineData("", 0, null, "End of json encountered")]
    [InlineData("   ", 3, null, "End of json encountered")]
    [InlineData("{", 1, null, "End of json encountered")]
    [InlineData("{ ", 2, null, "End of json encountered")]
    [InlineData("""{"a":""", 5, null, "End of json encountered")]
    [InlineData("""{"\"}""", 1, 5, "Unterminated string", NanoReadErrorKind.UnterminatedString)]
    [InlineData("""{"b": {},"e":tRue}""", 13, 17, "Invalid json literal")]
    [InlineData("""{"d":4true}""", 6, null, "Expected comma or end of object", NanoReadErrorKind.MissingSeparator)]
    [InlineData("""{"e"4.4.4}""", 4, null, "Expected colon after property name", NanoReadErrorKind.MissingColon)]
    [InlineData("""{"e":4.4.4}""", 5, 10, "Invalid number")]
    [InlineData("""{"e":4.4e43e}""", 5, 12, "Invalid number")]
    [InlineData("[01]", 1, 3, "Invalid number")]
    [InlineData("[-]", 1, 2, "Invalid number")]
    [InlineData("[1.]", 1, 3, "Invalid number")]
    [InlineData("[.5]", 1, null, "Unexpected character '.'")]
    [InlineData("[+1]", 1, null, "Unexpected character '+'")]
    [InlineData("""{"e":"\u234ø"}""", 6, 8, "Invalid escape sequence in string", NanoReadErrorKind.InvalidEscape)]
    [InlineData("""{"e":"\ø"}""", 6, 8, "Invalid escape sequence in string", NanoReadErrorKind.InvalidEscape)]
    [InlineData("[\"a\tb\"]", 3, null, "Unescaped control character in string")]
    [InlineData("""{"":[2,null,}, "e"}""", 12, null, "Unexpected character '}'")]
    [InlineData(
        """{"":[2,null}, "e"}""",
        11,
        null,
        "Expected comma or end of array",
        NanoReadErrorKind.MissingSeparator
    )]
    [InlineData("""{"title": {,}}""", 11, null, "Unexpected character ','")]
    [InlineData("""{1: 2}""", 1, null, "Keys in json object must be string")]
    [InlineData("""{"a": 1,}""", 7, null, "Trailing comma is not allowed")]
    [InlineData("[1,]", 2, null, "Trailing comma is not allowed")]
    [InlineData("[1,,2]", 3, null, "Unexpected character ','")]
    [InlineData("{} x", 3, null, "Unexpected trailing character 'x'")]
    [InlineData("1 2", 2, null, "Unexpected trailing character '2'")]
    [InlineData("nul", 0, 3, "Invalid json literal")]
    [InlineData("[1] // no", 4, null, "Unexpected trailing character '/'")]
    [InlineData("\u00A0{}", 0, null, "Unexpected character '\u00A0'")]
    [InlineData("\f{}", 0, null, "Unexpected character '\f'")]
    [InlineData("\"a\\", 0, 3, "Unterminated string", NanoReadErrorKind.UnterminatedString)]
    public void InvalidJson_GivesTheFirstProblem(
        string json,
        int index,
        int? endIndex,
        string message,
        object? kind = null
    )
    {
        using var reader = new NanoJsonReader();
        Assert.False(reader.TryRead(json, out NanoJsonValue root, out NanoReadError error));

        Assert.Equal(NanoJsonType.Undefined, root.Type);
        Assert.Equal(kind ?? NanoReadErrorKind.Syntax, error.Kind);
        Assert.Equal(message, error.Message);
        Assert.Equal(index, error.Index);
        Assert.Equal(endIndex, error.EndIndex);
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(json).Dispose());
    }

    [Fact]
    public void Error_HasLineAndColumnAndAnExcerpt()
    {
        const string json = "{\n    \"title\": {,},\n}\n";
        using var reader = new NanoJsonReader(allowTrailingCommas: true);
        Assert.False(reader.TryRead(json, out _, out NanoReadError error));

        Assert.Equal(2, error.Line);
        Assert.Equal(15, error.Column);
        Assert.Equal("Unexpected character ',' (line 2, column 15)", error.ToString());
        Assert.Equal(
            "Unexpected character ',' at index 16"
                + Environment.NewLine
                + "{␤    \"title\": {,},␤}␤"
                + Environment.NewLine
                + "                ^"
                + Environment.NewLine,
            error.Describe(json)
        );
    }

    [Fact]
    public void Error_MarksTheSpanOfAProblemThatHasOne()
    {
        const string json = """{"count": 01}""";
        using var reader = new NanoJsonReader();
        Assert.False(reader.TryRead(json, out _, out NanoReadError error));

        Assert.EndsWith(
            Environment.NewLine + "          ^~" + Environment.NewLine,
            error.Describe(json),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void ByteOrderMark_IsSkippedAndNotCounted()
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead("\uFEFF[1]", out NanoJsonValue root, out _));
        Assert.Equal(1, root.Start);

        Assert.False(reader.TryRead("\uFEFF[x]", out _, out NanoReadError error));
        Assert.Equal(2, error.Index);
        Assert.Equal(1, error.Line);
        Assert.Equal(2, error.Column);
    }

    [Theory]
    [InlineData("[1,]")]
    [InlineData("""{"a":1,}""")]
    [InlineData("""{"a":[1,2,],"b":{"c":null,},}""")]
    public void TrailingCommas_AreReadWhenAllowed(string json)
    {
        using var strict = new NanoJsonReader();
        Assert.False(strict.TryRead(json, out _, out _));

        using var lenient = new NanoJsonReader(allowTrailingCommas: true);
        Assert.True(lenient.TryRead(json, out NanoJsonValue root, out _));
        using var expected = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        AssertSame(expected.RootElement, root);
    }

    [Theory]
    [InlineData("// leading\n{\"a\": 1}")]
    [InlineData("{\"a\": /* inline */ 1 // trailing\n}")]
    [InlineData("/**/[/* a */1/* b */,/* c */2/* d */]/* e */")]
    [InlineData("[1] // at the end")]
    [InlineData("{/* * / ** */\"a\":/**/[]}")]
    public void Comments_AreSkippedWhenAllowed(string json)
    {
        using var strict = new NanoJsonReader();
        Assert.False(strict.TryRead(json, out _, out _));

        using var lenient = new NanoJsonReader(allowComments: true);
        Assert.True(lenient.TryRead(json, out NanoJsonValue root, out NanoReadError error), error.ToString());
        using var expected = JsonDocument.Parse(
            json,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }
        );
        AssertSame(expected.RootElement, root);
    }

    [Theory]
    [InlineData("[1] /* open", 4, "Unterminated comment")]
    [InlineData("[1 / 2]", 3, "Expected comma or end of array")]
    [InlineData("/", 0, "Unexpected character '/'")]
    [InlineData("{\"a\" /* c */ : 1}", 5, "Expected colon after property name")]
    [InlineData("[1] // a\u2028b\n", 8, "Unexpected line separator in comment")]
    public void Comments_ThatAreNotComments_AreProblems(string json, int index, string message)
    {
        using var reader = new NanoJsonReader(allowComments: true);
        Assert.False(reader.TryRead(json, out _, out NanoReadError error));
        Assert.Equal(message, error.Message);
        Assert.Equal(index, error.Index);
    }

    [Fact]
    public void Depth_IsLimitedWithoutRecursion()
    {
        using var reader = new NanoJsonReader();
        string atLimit = new string('[', 64) + new string(']', 64);
        Assert.True(reader.TryRead(atLimit, out _, out _));
        using (JsonDocument.Parse(atLimit)) { }

        string pastLimit = new string('[', 65) + new string(']', 65);
        Assert.False(reader.TryRead(pastLimit, out _, out NanoReadError error));
        Assert.Equal(NanoReadErrorKind.DepthExceeded, error.Kind);
        Assert.Equal("Maximum depth of 64 exceeded", error.Message);
        Assert.Equal(64, error.Index);
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(pastLimit).Dispose());

        Assert.False(reader.TryRead(new string('[', 200_000), out _, out error));
        Assert.Equal(NanoReadErrorKind.DepthExceeded, error.Kind);

        using var shallow = new NanoJsonReader(maxDepth: 2);
        Assert.True(shallow.TryRead("""{"a":[1]}""", out _, out _));
        Assert.False(shallow.TryRead("""{"a":[{}]}""", out _, out error));
        Assert.Equal(NanoReadErrorKind.DepthExceeded, error.Kind);
        Assert.Throws<ArgumentOutOfRangeException>(() => new NanoJsonReader(maxDepth: 0));
    }

    [Fact]
    public void Properties_AreFoundByNameAndTheLastOneWins()
    {
        using var reader = new NanoJsonReader(allowDuplicateKeys: true);
        Assert.True(
            reader.TryRead(
                """{"a":1,"DataTypeId":"x","a":2,"dataTypeId":"y","k\u0065y":true,"nested":{"a":3}}""",
                out NanoJsonValue root,
                out _
            )
        );

        Assert.Equal(2, root.GetProperty("a").GetNumber());
        Assert.Equal("x", root.GetProperty("DataTypeId").GetString());
        Assert.Equal("y", root.GetPropertyIgnoreCase("DATATYPEID").GetString());
        Assert.True(root.GetProperty("key".AsSpan()).GetBool());
        Assert.Equal(3, root.GetProperty("nested").GetProperty("a").GetNumber());
        Assert.Equal(6, root.Count);
    }

    [Theory]
    [InlineData("""{"a":1,"b":2,"a":3}""", 13, 16, "Duplicate key 'a'")]
    [InlineData("""{"a":{"k":1,"\u006b":2}}""", 12, 20, "Duplicate key 'k'")]
    [InlineData("""[{"":1,"":2}]""", 7, 9, "Duplicate key ''")]
    public void DuplicateKeys_AreAProblemWhenNotAllowed(string json, int index, int endIndex, string message)
    {
        using var lenient = new NanoJsonReader(allowDuplicateKeys: true);
        Assert.True(lenient.TryRead(json, out NanoJsonValue root, out _));
        using var expected = JsonDocument.Parse(json);
        AssertSame(expected.RootElement, root);

        using var strict = new NanoJsonReader();
        Assert.False(strict.TryRead(json, out _, out NanoReadError error));
        Assert.Equal(NanoReadErrorKind.DuplicateKey, error.Kind);
        Assert.Equal(message, error.Message);
        Assert.Equal(index, error.Index);
        Assert.Equal(endIndex, error.EndIndex);

        Assert.True(strict.TryRead("""{"a":{"a":1},"A":{"a":2},"b":[{"a":3},{"a":4}]}""", out _, out _));
    }

    [Fact]
    public void DuplicateKeys_AreFoundAmongManyKeys()
    {
        string many = "{" + string.Join(",", Enumerable.Range(0, 5000).Select(i => $"\"key{i}\":{i}")) + "}";
        using var strict = new NanoJsonReader();
        Assert.True(strict.TryRead(many, out NanoJsonValue root, out _));
        Assert.Equal(5000, root.Count);

        string twice = string.Concat(many.AsSpan(0, many.Length - 1), ",\"key4321\":0}");
        Assert.False(strict.TryRead(twice, out _, out NanoReadError error));
        Assert.Equal(NanoReadErrorKind.DuplicateKey, error.Kind);
        Assert.Equal("Duplicate key 'key4321'", error.Message);
        Assert.Equal(many.Length, error.Index);
    }

    [Fact]
    public void MissingProperties_AreUndefinedAndCanBeChained()
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead("""{"a":[1],"b":null}""", out NanoJsonValue root, out _));

        NanoJsonValue missing = root.GetProperty("missing");
        Assert.Equal(NanoJsonType.Undefined, missing.Type);
        Assert.Equal(default, missing);
        Assert.Equal(NanoJsonType.Undefined, missing.GetProperty("deeper").GetPropertyIgnoreCase("still").Type);
        Assert.Equal(NanoJsonType.Undefined, root.GetProperty("a").GetProperty("x").Type);
        Assert.Equal(NanoJsonType.Null, root.GetProperty("b").Type);
        Assert.Equal(0, missing.Count);
        Assert.Empty(missing.EnumerateArray());
        Assert.Empty(missing.EnumerateObject());
        Assert.Empty(root.GetProperty("b").EnumerateArray());
        Assert.Empty(root.EnumerateArray());
        Assert.False(missing.TryGetString(out _));
        Assert.False(missing.StringEquals(""));
        Assert.Equal(string.Empty, missing.ToString());
        Assert.Throws<InvalidOperationException>(() => missing.Start);
        Assert.False(root.GetProperty("a") is { Type: NanoJsonType.String });
    }

    [Fact]
    public void ArraysAndObjects_EnumerateInDocumentOrder()
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead("""{"a\n":[1,[2,3],{"b":4}],"c":{}, "d":[]}""", out NanoJsonValue root, out _));

        var names = new List<string>();
        foreach (NanoJsonProperty property in root.EnumerateObject())
        {
            names.Add(property.Name);
            Assert.Equal(NanoJsonType.String, property.Key.Type);
            Assert.True(property.IsPropertyName(property.NameSpan));
            Assert.True(property.IsPropertyNameIgnoreCase(property.Name.ToUpperInvariant().AsSpan()));
        }

        Assert.Equal(["a\n", "c", "d"], names);

        NanoJsonValue array = root.GetProperty("a\n");
        Assert.Equal(3, array.Count);
        Assert.Equal(["1", "[2,3]", """{"b":4}"""], array.EnumerateArray().Select(item => item.ToString()));
        Assert.Equal(0, root.GetProperty("c").Count);
        Assert.Empty(root.GetProperty("c").EnumerateObject());
        Assert.Empty(root.GetProperty("d").EnumerateArray());

        NanoJsonProperty first = root.EnumerateObject().First();
        Assert.Equal(
            """
            "a\n":[1,[2,3],{"b":4}]
            """,
            first.ToString()
        );
    }

    [Fact]
    public void Values_KnowTheirPlaceInTheDocument()
    {
        const string json = """{ "taskId": "Task_1", "n": [ 12 ] }""";
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(json, out NanoJsonValue root, out _));

        NanoJsonValue taskId = root.GetProperty("taskId");
        Assert.Equal("\"Task_1\"", json.Substring(taskId.Start, taskId.End - taskId.Start));
        Assert.Equal("\"Task_1\"", taskId.RawSpan.ToString());
        Assert.Equal("Task_1", taskId.GetStringSpan().ToString());
        Assert.Equal(0, root.Start);
        Assert.Equal(json.Length, root.End);
        Assert.Equal("[ 12 ]", root.GetProperty("n").ToString());
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("-0", 0)]
    [InlineData("42", 42)]
    [InlineData("-17", -17)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("-2147483648", int.MinValue)]
    public void TryGetInt32_ReadsWholeNumbers(string json, int expected)
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(json, out NanoJsonValue root, out _));
        Assert.True(root.TryGetInt32(out int value));
        Assert.Equal(expected, value);
        Assert.True(root.TryGetInt64(out long wide));
        Assert.Equal(expected, wide);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1e2")]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("\"1\"")]
    [InlineData("true")]
    [InlineData("null")]
    public void TryGetInt32_IsFalseForAnythingElse(string json)
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(json, out NanoJsonValue root, out _));
        Assert.False(root.TryGetInt32(out int value));
        Assert.Equal(0, value);
    }

    [Theory]
    [InlineData("9223372036854775807", long.MaxValue, true)]
    [InlineData("-9223372036854775808", long.MinValue, true)]
    [InlineData("9223372036854775808", 0, false)]
    [InlineData("-9223372036854775809", 0, false)]
    [InlineData("123456789012345678901234567890", 0, false)]
    public void TryGetInt64_KnowsItsRange(string json, long expected, bool fits)
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead(json, out NanoJsonValue root, out _));
        Assert.Equal(fits, root.TryGetInt64(out long value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Numbers_ReadTheSameInAnyCulture()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("nb-NO");
            using var reader = new NanoJsonReader();
            Assert.True(reader.TryRead("[1.5, -2.25e1, 1e999, -1e999]", out NanoJsonValue root, out _));
            double[] numbers = [.. root.EnumerateArray().Select(item => item.GetNumber())];
            Assert.Equal([1.5, -22.5, double.PositiveInfinity, double.NegativeInfinity], numbers);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void TypedGetters_ReadOnlyTheirOwnType()
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead("""["text", true, false, 7, null]""", out NanoJsonValue root, out _));
        NanoJsonValue[] items = [.. root.EnumerateArray()];

        Assert.True(items[0].TryGetString(out string text));
        Assert.Equal("text", text);
        Assert.True(items[0].StringEquals("text"));
        Assert.False(items[0].StringEquals("Text"));
        Assert.False(items[3].StringEquals("7"));
        Assert.True(items[1].TryGetBool(out bool yes) && yes);
        Assert.True(items[2].TryGetBool(out bool no) && !no);
        Assert.True(items[3].TryGetDouble(out double seven));
        Assert.Equal(7, seven);

        Assert.False(items[3].TryGetString(out _));
        Assert.False(items[0].TryGetBool(out _));
        Assert.False(items[1].TryGetDouble(out _));
        Assert.False(items[4].TryGetInt64(out _));

        Assert.Throws<InvalidOperationException>(() => items[3].GetString());
        Assert.Throws<InvalidOperationException>(() => items[3].GetStringSpan().Length);
        Assert.Throws<InvalidOperationException>(() => items[0].GetBool());
        Assert.Throws<InvalidOperationException>(() => items[4].GetNumber());
    }

    [Fact]
    public void Values_StopWorkingWhenTheReaderReadsAgainOrIsDisposed()
    {
        var reader = new NanoJsonReader();
        Assert.True(reader.TryRead("""{"a":[1]}""", out NanoJsonValue first, out _));
        NanoJsonArrayEnumerator items = first.GetProperty("a").EnumerateArray();

        Assert.True(reader.TryRead("""{"a":[2]}""", out NanoJsonValue second, out _));
        Assert.Throws<InvalidOperationException>(() => first.Type);
        Assert.Throws<InvalidOperationException>(() => first.GetProperty("a"));
        Assert.Throws<InvalidOperationException>(() => items.MoveNext());
        Assert.NotEqual(first, second);
        Assert.Equal(2, second.GetProperty("a").EnumerateArray().First().GetNumber());

        // A failed read ends the earlier one as well.
        Assert.False(reader.TryRead("[", out _, out _));
        Assert.Throws<InvalidOperationException>(() => second.Type);

        Assert.True(reader.TryRead("[]", out NanoJsonValue third, out _));
        reader.Dispose();
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => third.Type);
        Assert.Throws<ObjectDisposedException>(() => reader.TryRead("[]", out _, out _));
        Assert.Throws<ArgumentNullException>(() => new NanoJsonReader().TryRead(null!, out _, out _));
    }

    [Fact]
    public void EveryPrefixOfADocument_IsReadOrRefusedAsSystemTextJsonDoes()
    {
        using var reader = new NanoJsonReader(allowDuplicateKeys: true);
        for (int length = 0; length <= Metadata.Length; length++)
        {
            AssertAgreesWithSystemTextJson(reader, Metadata.Substring(0, length), default);
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void MutatedDocuments_AreReadOrRefusedAsSystemTextJsonDoes(
        bool allowTrailingCommas,
        bool allowComments,
        bool allowDuplicateKeys
    )
    {
        string[] seeds =
        [
            Metadata,
            """{"a":[1,2,"x\"y\n",true,false,null],"b":{"k":"v"},"c":-0.5e+3,}""",
            """{"a":1,"b":2,"c":{"a":1,"\u0061b":2,"ab":3},"d":4,"e":5,"f":6,"g":7,"h":8,"i":9,"j":10,"k":11}""",
            "[/* c */ 1, // d\n [2.0, {\"k\\u0041\": [null,],},],]",
        ];
        const string alphabet = "{}[],:\"'\\ \t\r\n019-+.eEtfnux/*\0";
        var options = new JsonDocumentOptions
        {
            AllowTrailingCommas = allowTrailingCommas,
            CommentHandling = allowComments ? JsonCommentHandling.Skip : JsonCommentHandling.Disallow,
            AllowDuplicateProperties = allowDuplicateKeys,
        };
        var random = new Random(12345);
        using var reader = new NanoJsonReader(allowTrailingCommas, allowComments, allowDuplicateKeys);

        foreach (string seed in seeds)
        {
            for (int i = 0; i < 2000; i++)
            {
                var chars = new List<char>(seed);
                int edits = random.Next(1, 4);
                for (int e = 0; e < edits; e++)
                {
                    int operation = random.Next(4);
                    if (operation == 0 && chars.Count > 0)
                    {
                        chars.RemoveAt(random.Next(chars.Count));
                    }
                    else if (operation == 1)
                    {
                        chars.Insert(random.Next(chars.Count + 1), alphabet[random.Next(alphabet.Length)]);
                    }
                    else if (operation == 2 && chars.Count > 0)
                    {
                        chars[random.Next(chars.Count)] = alphabet[random.Next(alphabet.Length)];
                    }
                    else if (chars.Count > 0)
                    {
                        int start = random.Next(chars.Count);
                        chars.RemoveRange(start, Math.Min(random.Next(1, 4), chars.Count - start));
                    }
                }

                AssertAgreesWithSystemTextJson(reader, new string([.. chars]), options);
            }
        }
    }

    [Fact]
    public void AnEnumeratorThatHasMoved_StillGivesAForeachEveryEntry()
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead("""{"a":[1,2],"b":3}""", out NanoJsonValue root, out _));

        NanoJsonArrayEnumerator items = root.GetProperty("a").EnumerateArray();
        Assert.True(items.MoveNext());
        int count = 0;
        foreach (NanoJsonValue item in items)
        {
            count++;
        }

        Assert.Equal(2, count);
        Assert.Equal(["1", "2"], items.Select(item => item.ToString()));
        Assert.Equal("1", items.Current.ToString());

        NanoJsonObjectEnumerator properties = root.EnumerateObject();
        Assert.True(properties.MoveNext());
        Assert.Equal(["a", "b"], properties.Select(property => property.Name));
        Assert.Equal("a", properties.Current.Name);
    }

    [Fact]
    public void Describe_EndsItsMarkerWhereTheExcerptEnds()
    {
        string json = "{ /* " + new string('x', 500);
        using var reader = new NanoJsonReader(allowComments: true);
        Assert.False(reader.TryRead(json, out _, out NanoReadError error));
        Assert.Equal(json.Length, error.EndIndex);

        string[] lines = error.Describe(json).Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        Assert.Equal("Unterminated comment at index 2 to 505", lines[0]);
        Assert.Equal(80, lines[1].Length);
        Assert.Equal("  ^" + new string('~', 77), lines[2]);
    }

    [Fact]
    public void ASurrogatePairInEscapes_IsOneCharacter()
    {
        using var reader = new NanoJsonReader();
        Assert.True(reader.TryRead("[\"\\uD83D\\uDE00\"]", out NanoJsonValue root, out _));

        Assert.Equal(char.ConvertFromUtf32(0x1F600), root.EnumerateArray().First().GetString());
    }

    [Fact]
    public void APropertyAsText_IsWhatTheDocumentWrites()
    {
        using var reader = new NanoJsonReader(allowComments: true);
        Assert.True(reader.TryRead("""{ "a" : /* one */ 1, "b":[2] }""", out NanoJsonValue root, out _));

        Assert.Equal(
            ["\"a\" : /* one */ 1", "\"b\":[2]"],
            root.EnumerateObject().Select(property => property.ToString())
        );
    }

    [Fact]
    public void ReadingAgainWithOneReader_AllocatesNothing()
    {
        using var reader = new NanoJsonReader();
        for (int i = 0; i < 10; i++)
        {
            ReadAndWalk(reader, Metadata);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int values = ReadAndWalk(reader, Metadata);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(49, values);
        Assert.Equal(0, allocated);
    }

    // No assertions in here, since they allocate.
    private static int ReadAndWalk(NanoJsonReader reader, string json)
    {
        if (!reader.TryRead(json, out NanoJsonValue root, out _))
        {
            return -1;
        }

        int show = root.GetPropertyIgnoreCase("ONENTRY").GetProperty("show").GetStringSpan().Length;
        return show == 9 ? Walk(root) : -1;
    }

    private static int Walk(NanoJsonValue value)
    {
        int count = 1;
        switch (value.Type)
        {
            case NanoJsonType.Object:
                foreach (NanoJsonProperty property in value.EnumerateObject())
                {
                    count += property.NameSpan.Length > 0 ? 1 : 0;
                    count += Walk(property.Value);
                }

                break;
            case NanoJsonType.Array:
                foreach (NanoJsonValue item in value.EnumerateArray())
                {
                    count += Walk(item);
                }

                break;
            case NanoJsonType.String:
                count += value.GetStringSpan().Length >= 0 ? 0 : 1;
                break;
            case NanoJsonType.Number:
                bool read = _aDoubleIsParsedFromAString
                    ? value.TryGetInt64(out _) || value.RawSpan.Length > 0
                    : value.TryGetDouble(out _);
                count += read ? 0 : 1;
                break;
        }

        return count;
    }

    private static void AssertAgreesWithSystemTextJson(NanoJsonReader reader, string json, JsonDocumentOptions options)
    {
        JsonDocument? expected = null;
        try
        {
            expected = JsonDocument.Parse(json, options);
        }
        catch (JsonException) { }

        using (expected)
        {
            bool read = reader.TryRead(json, out NanoJsonValue root, out NanoReadError error);
            Assert.True(
                read == expected is not null,
                $"System.Text.Json {(expected is null ? "refuses" : "reads")} what the reader "
                    + $"{(read ? "reads" : "refuses with " + error)}: {json}"
            );
            if (expected is not null)
            {
                AssertSame(expected.RootElement, root);
            }
            else
            {
                Assert.NotEqual(NanoReadErrorKind.None, error.Kind);
                Assert.InRange(error.Index, 0, json.Length);
                Assert.NotEmpty(error.Describe(json));
            }
        }
    }

    private static void AssertSame(JsonElement expected, NanoJsonValue actual)
    {
        switch (expected.ValueKind)
        {
            case JsonValueKind.Null:
                Assert.Equal(NanoJsonType.Null, actual.Type);
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                Assert.Equal(NanoJsonType.Boolean, actual.Type);
                Assert.Equal(expected.GetBoolean(), actual.GetBool());
                break;
            case JsonValueKind.Number:
                Assert.Equal(NanoJsonType.Number, actual.Type);
                Assert.Equal(expected.GetRawText(), actual.RawSpan.ToString());
                Assert.Equal(expected.GetDouble(), actual.GetNumber());
                Assert.Equal(
                    expected.TryGetInt64(out long wide) && IsWholeNumber(expected),
                    actual.TryGetInt64(out long value)
                );
                Assert.Equal(IsWholeNumber(expected) ? wide : 0, value);
                break;
            case JsonValueKind.String:
                Assert.Equal(NanoJsonType.String, actual.Type);
                Assert.Equal(expected.GetString(), actual.GetString());
                Assert.True(actual.StringEquals(expected.GetString()!));
                Assert.Equal(expected.GetRawText(), actual.RawSpan.ToString());
                break;
            case JsonValueKind.Array:
                Assert.Equal(NanoJsonType.Array, actual.Type);
                Assert.Equal(expected.GetArrayLength(), actual.Count);
                NanoJsonArrayEnumerator items = actual.EnumerateArray();
                foreach (JsonElement item in expected.EnumerateArray())
                {
                    Assert.True(items.MoveNext());
                    AssertSame(item, items.Current);
                }

                Assert.False(items.MoveNext());
                break;
            case JsonValueKind.Object:
                Assert.Equal(NanoJsonType.Object, actual.Type);
                Assert.Equal(expected.GetPropertyCount(), actual.Count);
                NanoJsonObjectEnumerator properties = actual.EnumerateObject();
                foreach (JsonProperty property in expected.EnumerateObject())
                {
                    Assert.True(properties.MoveNext());
                    Assert.Equal(property.Name, properties.Current.Name);
                    AssertSame(property.Value, properties.Current.Value);

                    // Both take the last property of a name.
                    AssertSame(expected.GetProperty(property.Name), actual.GetProperty(property.Name));
                }

                Assert.False(properties.MoveNext());
                break;
            default:
                Assert.Fail($"Unexpected {expected.ValueKind}.");
                break;
        }
    }

    // System.Text.Json reads 1.0 and 1e2 as whole numbers. The reader only takes a number written as one.
    private static bool IsWholeNumber(JsonElement number) =>
        number.GetRawText().All(c => c is '-' or (>= '0' and <= '9'));
}
