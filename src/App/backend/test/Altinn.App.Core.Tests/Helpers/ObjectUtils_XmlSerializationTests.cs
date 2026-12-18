using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit.Abstractions;

// ReSharper disable InconsistentNaming

namespace Altinn.App.Core.Tests.Helpers;

public class ObjectUtils_XmlSerializationTests(ITestOutputHelper _output)
{
    private readonly Mock<ILogger> _loggerMock = new();

    [XmlRoot(ElementName = "model")]
    public class YttersteObjekt
    {
        [XmlElement("aarets", Order = 1)]
        [JsonPropertyName("aarets")]
        public NullableDecimalMedORID? DecimalMedOrid { get; set; }

        public bool ShouldSerializeDecimalMedOrid() => DecimalMedOrid?.valueNullable != null;

        [XmlElement("aarets2", Order = 2)]
        [JsonPropertyName("aarets2")]
        public StringMedORID? StringMedOrid { get; set; }

        public bool ShouldSerializeStringMedOrid() => StringMedOrid?.value != null;

        [XmlElement("aarets3", Order = 3)]
        [JsonPropertyName("aarets3")]
        public string? NormalString { get; set; }

        public bool ShouldSerializeNormalString() => NormalString != "should not serialize";

        [XmlElement("aarets4", Order = 4)]
        [JsonPropertyName("aarets4")]
        public decimal? NullableDecimal { get; set; }

        public bool ShouldSerializeNullableDecimal()
        {
            return NullableDecimal != null && NullableDecimal != 1234567890;
        }

        [XmlElement("aarets5", Order = 5)]
        [JsonPropertyName("aarets5")]
        public decimal Decimal { get; set; }

        public bool ShouldSerializeDecimal()
        {
            return Decimal != 1234567890;
        }

        [XmlElement("children", Order = 6)]
        public List<YttersteObjekt>? Children { get; set; }
    }

    public class NullableDecimalMedORID
    {
        [XmlText]
        [JsonIgnore]
        public decimal value
        {
            get => valueNullable ?? default;
            set { this.valueNullable = value; }
        }

        [XmlIgnore]
        [JsonPropertyName("value")]
        public decimal? valueNullable { get; set; }

        [XmlAttribute("orid")]
        [JsonPropertyName("orid")]
        [BindNever]
        public string orid => "30320";
    }

    public class StringMedORID
    {
        [XmlText()]
        public string? value { get; set; }

        [XmlAttribute("orid")]
        [BindNever]
        public string orid => "30321";
    }

    public static TheoryData<decimal?> DecimalTests =>
        new()
        {
            { 123 },
            { 123.456m },
            { null },
        };

    public static TheoryData<string?, string?> StringTests =>
        new()
        {
            // originalValue, storedValue
            { null, null },
            { "some", "some" },
            { string.Empty, null },
            { " ", null },
            { "  ", null },
            { "  a", "  a" },
            { "  a ", "  a " },
            { "a  ", "a  " },
            { "a", "a" },
            { "a.", "a." },
            { "a.📚", "a.📚" },
            { "\n\n", null },
            { "\n\na", "\n\na" },
            { "a\n\n", "a\n\n" },
            { "a\nb", "a\nb" },
        };

    [Theory]
    [MemberData(nameof(StringTests))]
    public void TestPrepareForStorage(string? value, string? storedValue)
    {
        var test = CreateObject(value);

        ObjectUtils.PrepareModelForXmlStorage(test);

        AssertObject(test, value, storedValue);
    }

    [Fact]
    public void TestInvalidXmlCharsAreHandled()
    {
        var input = "'\u0002'"; // Represents start of text (␂)
        var output = "'\uFFFD'"; // Represents replacement character (�)

        var test = new YttersteObjekt { NormalString = input };

        ObjectUtils.PrepareModelForXmlStorage(test);

        Assert.Equal(output, test.NormalString);
    }

    [Theory]
    [MemberData(nameof(StringTests))]
    public void TestSerializeDeserializeAsStorage(string? value, string? storedValue)
    {
        var test = CreateObject(value);

        // Serialize and deserialize twice to ensure that all changes in serialization is applied
        var testResult = SerializeDeserialize(test);
        testResult = SerializeDeserialize(testResult);

        AssertObject(testResult, value, storedValue);
    }

    private YttersteObjekt SerializeDeserialize(YttersteObjekt test)
    {
        // Serialize
        using var serializationStream = new MemoryStream();
        var modelSerializer = new ModelSerializationService(null!);
        var serialized = modelSerializer.SerializeToXml(test);

        serializationStream.Seek(0, SeekOrigin.Begin);
        _output.WriteLine(Encoding.UTF8.GetString(serialized.Span));

        // Deserialize
        var deserialized = modelSerializer.DeserializeXml(serialized.Span, typeof(YttersteObjekt));
        var testResult = Assert.IsType<YttersteObjekt>(deserialized);

        return testResult;
    }

    [Theory]
    [MemberData(nameof(StringTests))]
    public void TestSerializeDeserializeAsJson(string? value, string? storedValue)
    {
        _output.WriteLine($"Direct Json Serialization does not change {value} into {storedValue}");

        var test = CreateObject(value);

        // Serialize
        var json = JsonSerializer.Serialize(test);
        _output.WriteLine(json);

        // Deserialize
        var testResult = JsonSerializer.Deserialize<YttersteObjekt>(json)!;

        if (value is null)
        {
            // JsonSerialization does not set the parent object aarets2 to null, so we do that manually for all test cases to work
            Assert.NotNull(testResult.StringMedOrid);
            Assert.Null(testResult.StringMedOrid!.value);
            testResult.StringMedOrid = null;
            var child = Assert.Single(testResult.Children!);
            Assert.NotNull(child.StringMedOrid);
            Assert.Null(child.StringMedOrid!.value);
            child.StringMedOrid = null;
        }

        AssertObject(testResult, value, value);
    }

    private static YttersteObjekt CreateObject(string? value)
    {
        var test = new YttersteObjekt
        {
            StringMedOrid = new StringMedORID { value = value },
            NormalString = value,
            Children = new List<YttersteObjekt>
            {
                new YttersteObjekt
                {
                    StringMedOrid = new StringMedORID { value = value },
                    NormalString = value,
                },
            },
        };

        Assert.Null(test.DecimalMedOrid);
        Assert.NotNull(test.StringMedOrid);
        Assert.Equal(value, test.StringMedOrid!.value);
        Assert.Equal("30321", test.StringMedOrid.orid);
        var child = Assert.Single(test.Children);
        Assert.Null(child.DecimalMedOrid);
        Assert.NotNull(child.StringMedOrid);
        Assert.Equal(value, child.StringMedOrid!.value);
        Assert.Equal("30321", child.StringMedOrid.orid);
        Assert.Equal(value, child.NormalString);
        return test;
    }

    private static void AssertObject(YttersteObjekt test, string? normalValue, string? xmlTextValue)
    {
        Assert.Null(test.DecimalMedOrid);
        if (xmlTextValue is null)
        {
            Assert.Null(test.StringMedOrid);
        }
        else
        {
            Assert.NotNull(test.StringMedOrid);
            Assert.Equal(xmlTextValue, test.StringMedOrid!.value);
            Assert.Equal("30321", test.StringMedOrid.orid);
        }

        Assert.Equal(normalValue, test.NormalString);
        var child = Assert.Single(test.Children!);
        Assert.Null(child.DecimalMedOrid);
        if (xmlTextValue is null)
        {
            Assert.Null(child.StringMedOrid);
        }
        else
        {
            Assert.NotNull(child.StringMedOrid);
            Assert.Equal(xmlTextValue, child.StringMedOrid!.value);
            Assert.Equal("30321", child.StringMedOrid.orid);
        }

        Assert.Equal(normalValue, child.NormalString);
    }

    [Theory]
    [MemberData(nameof(DecimalTests))]
    public void TestPrepareForStorage_Decimal(decimal? value)
    {
        var test = CreateObject(value);

        ObjectUtils.PrepareModelForXmlStorage(test);

        // prepareForXmlStorage should set all empty strings to null
        // but serialization only sets [XmlText] strings to null
        AssertObject(test, value);
    }

    [Theory]
    [MemberData(nameof(DecimalTests))]
    public void TestSerializeDeserializeAsStorage_Decimal(decimal? value)
    {
        var test = CreateObject(value);

        // Serialize and deserialize twice to ensure that all changes in serialization is applied
        var testResult = SerializeDeserialize(test);
        testResult = SerializeDeserialize(testResult);

        AssertObject(testResult, value);
    }

    [Theory]
    [MemberData(nameof(DecimalTests))]
    public void TestSerializeDeserializeAsJson_Decimal(decimal? value)
    {
        var test = CreateObject(value);

        // Serialize
        var json = JsonSerializer.Serialize(test);
        _output.WriteLine(json);

        // Deserialize
        var testResult = JsonSerializer.Deserialize<YttersteObjekt>(json)!;

        if (value is null)
        {
            // JsonSerialization does not set the parent object StringMedOrid to null, so we do that manually for all test cases to work
            Assert.NotNull(testResult.DecimalMedOrid);
            Assert.Null(testResult.DecimalMedOrid!.valueNullable);
            testResult.DecimalMedOrid = null;
            var child = Assert.Single(testResult.Children!);
            Assert.NotNull(child.DecimalMedOrid);
            Assert.Null(child.DecimalMedOrid!.valueNullable);
            child.DecimalMedOrid = null;
        }

        AssertObject(testResult, value);
    }

    private static YttersteObjekt CreateObject(decimal? value)
    {
        var test = new YttersteObjekt
        {
            DecimalMedOrid = new NullableDecimalMedORID { valueNullable = value },
            NullableDecimal = value,
            Decimal = value ?? default,
            Children = new List<YttersteObjekt>
            {
                new YttersteObjekt
                {
                    DecimalMedOrid = new NullableDecimalMedORID { valueNullable = value },
                    NullableDecimal = value,
                    Decimal = value ?? default,
                },
            },
        };

        Assert.Null(test.StringMedOrid);
        Assert.NotNull(test.DecimalMedOrid);
        Assert.Equal(value, test.DecimalMedOrid!.valueNullable);
        Assert.Equal("30320", test.DecimalMedOrid.orid);
        Assert.Equal(value ?? default, test.Decimal);
        Assert.Equal(value, test.NullableDecimal);
        var child = Assert.Single(test.Children);
        Assert.Null(child.StringMedOrid);
        Assert.NotNull(child.DecimalMedOrid);
        Assert.Equal(value, child.DecimalMedOrid!.valueNullable);
        Assert.Equal("30320", child.DecimalMedOrid.orid);
        Assert.Equal(value ?? default, child.Decimal);
        Assert.Equal(value, child.NullableDecimal);
        return test;
    }

    private static void AssertObject(YttersteObjekt test, decimal? value)
    {
        Assert.Null(test.StringMedOrid);
        if (value is null)
        {
            Assert.Null(test.DecimalMedOrid);
        }
        else
        {
            Assert.NotNull(test.DecimalMedOrid);
            Assert.Equal(value, test.DecimalMedOrid!.valueNullable);
            Assert.Equal("30320", test.DecimalMedOrid.orid);
        }

        Assert.Equal(value ?? default, test.Decimal);
        Assert.Equal(value, test.NullableDecimal);
        var child = Assert.Single(test.Children!);
        Assert.Null(child.StringMedOrid);
        if (value is null)
        {
            Assert.Null(child.DecimalMedOrid);
        }
        else
        {
            Assert.NotNull(child.DecimalMedOrid);
            Assert.Equal(value, child.DecimalMedOrid!.valueNullable);
            Assert.Equal("30320", child.DecimalMedOrid.orid);
        }

        Assert.Equal(value ?? default, child.Decimal);
        Assert.Equal(value, child.NullableDecimal);
    }

    [Fact]
    public void VerifyShouldSerialize()
    {
        var test = new YttersteObjekt
        {
            DecimalMedOrid = new(),
            StringMedOrid = new(),
            NormalString = "should not serialize",
            NullableDecimal = 1234567890,
            Decimal = 1234567890,
        };

        Assert.NotNull(test.DecimalMedOrid);
        Assert.NotNull(test.StringMedOrid);
        Assert.NotNull(test.NormalString);
        Assert.NotNull(test.NullableDecimal);
        Assert.NotEqual(0, test.Decimal);

        ObjectUtils.PrepareModelForXmlStorage(test);

        Assert.Null(test.DecimalMedOrid);
        Assert.Null(test.StringMedOrid);
        Assert.Null(test.NormalString);
        Assert.Null(test.NullableDecimal);
        Assert.Equal(default, test.Decimal);
    }
}
