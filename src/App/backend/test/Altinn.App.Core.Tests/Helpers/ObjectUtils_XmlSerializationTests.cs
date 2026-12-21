using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.AppModel;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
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

        test.NormalString.Should().Be(output);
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
        var testResult = deserialized.Should().BeOfType<YttersteObjekt>().Which;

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
            testResult.StringMedOrid.Should().NotBeNull();
            testResult.StringMedOrid!.value.Should().BeNull();
            testResult.StringMedOrid = null;
            var child = testResult.Children.Should().ContainSingle().Which;
            child.StringMedOrid.Should().NotBeNull();
            child.StringMedOrid!.value.Should().BeNull();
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

        test.DecimalMedOrid.Should().BeNull();
        test.StringMedOrid.Should().NotBeNull();
        test.StringMedOrid!.value.Should().Be(value);
        test.StringMedOrid.orid.Should().Be("30321");
        var child = test.Children.Should().ContainSingle().Which;
        child.DecimalMedOrid.Should().BeNull();
        child.StringMedOrid.Should().NotBeNull();
        child.StringMedOrid!.value.Should().Be(value);
        child.StringMedOrid.orid.Should().Be("30321");
        child.NormalString.Should().Be(value);
        return test;
    }

    private static void AssertObject(YttersteObjekt test, string? normalValue, string? xmlTextValue)
    {
        test.DecimalMedOrid.Should().BeNull();
        if (xmlTextValue is null)
        {
            test.StringMedOrid.Should().BeNull();
        }
        else
        {
            test.StringMedOrid.Should().NotBeNull();
            test.StringMedOrid!.value.Should().Be(xmlTextValue);
            test.StringMedOrid.orid.Should().Be("30321");
        }

        test.NormalString.Should().Be(normalValue);
        var child = test.Children.Should().ContainSingle().Which;
        child.DecimalMedOrid.Should().BeNull();
        if (xmlTextValue is null)
        {
            child.StringMedOrid.Should().BeNull();
        }
        else
        {
            child.StringMedOrid.Should().NotBeNull();
            child.StringMedOrid!.value.Should().Be(xmlTextValue);
            child.StringMedOrid.orid.Should().Be("30321");
        }

        child.NormalString.Should().Be(normalValue);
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
            testResult.DecimalMedOrid.Should().NotBeNull();
            testResult.DecimalMedOrid!.valueNullable.Should().BeNull();
            testResult.DecimalMedOrid = null;
            var child = testResult.Children.Should().ContainSingle().Which;
            child.DecimalMedOrid.Should().NotBeNull();
            child.DecimalMedOrid!.valueNullable.Should().BeNull();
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

        test.StringMedOrid.Should().BeNull();
        test.DecimalMedOrid.Should().NotBeNull();
        test.DecimalMedOrid!.valueNullable.Should().Be(value);
        test.DecimalMedOrid.orid.Should().Be("30320");
        test.Decimal.Should().Be(value ?? default);
        test.NullableDecimal.Should().Be(value);
        var child = test.Children.Should().ContainSingle().Which;
        child.StringMedOrid.Should().BeNull();
        child.DecimalMedOrid.Should().NotBeNull();
        child.DecimalMedOrid!.valueNullable.Should().Be(value);
        child.DecimalMedOrid.orid.Should().Be("30320");
        child.Decimal.Should().Be(value ?? default);
        child.NullableDecimal.Should().Be(value);
        return test;
    }

    private static void AssertObject(YttersteObjekt test, decimal? value)
    {
        test.StringMedOrid.Should().BeNull();
        if (value is null)
        {
            test.DecimalMedOrid.Should().BeNull();
        }
        else
        {
            test.DecimalMedOrid.Should().NotBeNull();
            test.DecimalMedOrid!.valueNullable.Should().Be(value);
            test.DecimalMedOrid.orid.Should().Be("30320");
        }

        test.Decimal.Should().Be(value ?? default);
        test.NullableDecimal.Should().Be(value);
        var child = test.Children.Should().ContainSingle().Which;
        child.StringMedOrid.Should().BeNull();
        if (value is null)
        {
            child.DecimalMedOrid.Should().BeNull();
        }
        else
        {
            child.DecimalMedOrid.Should().NotBeNull();
            child.DecimalMedOrid!.valueNullable.Should().Be(value);
            child.DecimalMedOrid.orid.Should().Be("30320");
        }

        child.Decimal.Should().Be(value ?? default);
        child.NullableDecimal.Should().Be(value);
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

        test.DecimalMedOrid.Should().NotBeNull();
        test.StringMedOrid.Should().NotBeNull();
        test.NormalString.Should().NotBeNull();
        test.NullableDecimal.Should().NotBeNull();
        test.Decimal.Should().NotBe(0);

        ObjectUtils.PrepareModelForXmlStorage(test);

        test.DecimalMedOrid.Should().BeNull();
        test.StringMedOrid.Should().BeNull();
        test.NormalString.Should().BeNull();
        test.NullableDecimal.Should().BeNull();
        test.Decimal.Should().Be(default);
    }

    public class WithInitializer
    {
        public string? Note { get; set; }

        public string? Status { get; set; } = "new";

        public bool ShouldSerializeStatus() => Note is not null;

        public Child? Child { get; set; } = new() { Value = "new" };

        public bool ShouldSerializeChild() => Note is not null;
    }

    public class Child
    {
        public string? Value { get; set; }
    }

    public class WithSideEffect
    {
        [XmlIgnore]
        public int? Count { get; set; }

        [XmlAttribute("count")]
        public int CountXmlValue
        {
            get => Count ?? default;
            set => Count = value;
        }

        public bool ShouldSerializeCountXmlValue() => Count.HasValue;
    }

    public class WithoutParameterlessConstructor(string note)
    {
        public string Note { get; set; } = note;

        public string? Status { get; set; } = "new";

        public bool ShouldSerializeStatus() => false;
    }

    private static T XmlRoundTrip<T>(T model)
    {
        var serializer = new XmlSerializer(typeof(T));
        using var stream = new MemoryStream();
        serializer.Serialize(stream, model);
        stream.Seek(0, SeekOrigin.Begin);
        return (T)serializer.Deserialize(stream)!;
    }

    public static TheoryData<string?> InitializerStatuses =>
        new()
        {
            { "draft" },
            { null },
            { "new" },
        };

    [Theory]
    [MemberData(nameof(InitializerStatuses))]
    public void PrepareForStorage_ShouldSerializeFalse_KeepsValueOfNewObject(string? status)
    {
        var model = new WithInitializer
        {
            Status = status,
            Child = new() { Value = "edited" },
        };
        var roundTripped = XmlRoundTrip(model);

        ObjectUtils.PrepareModelForXmlStorage(model);

        roundTripped.Status.Should().Be("new");
        roundTripped.Child.Should().BeEquivalentTo(new Child { Value = "new" });
        model.Should().BeEquivalentTo(roundTripped);
    }

    [Fact]
    public void PrepareForStorage_ShouldSerializeTrue_KeepsValue()
    {
        var model = new WithInitializer
        {
            Note = "note",
            Status = "draft",
            Child = new() { Value = "edited" },
        };
        var roundTripped = XmlRoundTrip(model);

        ObjectUtils.PrepareModelForXmlStorage(model);

        model.Status.Should().Be("draft");
        model.Child.Should().BeEquivalentTo(new Child { Value = "edited" });
        model.Should().BeEquivalentTo(roundTripped);
    }

    [Fact]
    public void PrepareForStorage_ShouldSerializeFalse_DoesNotRunSetterWhenValueMatches()
    {
        var model = new WithSideEffect();
        var roundTripped = XmlRoundTrip(model);

        ObjectUtils.PrepareModelForXmlStorage(model);

        roundTripped.Count.Should().BeNull();
        model.Count.Should().BeNull();
    }

    [Fact]
    public void PrepareForStorage_ShouldSerializeFalse_WithoutParameterlessConstructor_UsesDefault()
    {
        var model = new WithoutParameterlessConstructor("note");

        ObjectUtils.PrepareModelForXmlStorage(model);

        model.Status.Should().BeNull();
        model.Note.Should().Be("note");
    }

    public class NullWithInitializers
    {
        public string? Element { get; set; } = "new";

        [XmlAttribute("attribute")]
        public string? Attribute { get; set; } = "new";

        public Child? Child { get; set; } = new() { Value = "new" };

        public TextWithInitializer? Text { get; set; } = new();

        public int? NullableInt { get; set; } = 5;

        [XmlElement(IsNullable = true)]
        public string? Nillable { get; set; } = "new";

        [XmlIgnore]
        public string? Ignored { get; set; } = "new";
    }

    public class TextWithInitializer
    {
        [XmlText]
        public string? Value { get; set; } = "new";

        [XmlAttribute("orid")]
        [BindNever]
        public string Orid => "30321";
    }

    [Fact]
    public void PrepareForStorage_NullLeftOutOfXml_KeepsValueOfNewObject()
    {
        var model = new NullWithInitializers
        {
            Element = null,
            Attribute = null,
            Child = null,
            Text = new() { Value = null },
            NullableInt = null,
            Nillable = null,
            Ignored = null,
        };
        var roundTripped = XmlRoundTrip(model);

        ObjectUtils.PrepareModelForXmlStorage(model);

        roundTripped.Element.Should().Be("new");
        roundTripped.NullableInt.Should().BeNull();
        roundTripped.Nillable.Should().BeNull();
        model.Should().BeEquivalentTo(roundTripped, options => options.Excluding(m => m.Ignored));
        model.Ignored.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void PrepareForStorage_EmptyXmlText_KeepsValueOfNewObject(string text)
    {
        var model = new NullWithInitializers { Text = new() { Value = text } };
        var roundTripped = XmlRoundTrip(model);

        ObjectUtils.PrepareModelForXmlStorage(model);

        roundTripped.Text!.Value.Should().Be("new");
        model.Should().BeEquivalentTo(roundTripped, options => options.Excluding(m => m.Ignored));
    }

    [Fact]
    public void PrepareForStorage_ValuesInXml_AreKept()
    {
        var model = new NullWithInitializers
        {
            Element = "edited",
            Attribute = "edited",
            Child = new() { Value = "edited" },
            Text = new() { Value = "edited" },
            NullableInt = 7,
            Nillable = "edited",
        };
        var roundTripped = XmlRoundTrip(model);

        ObjectUtils.PrepareModelForXmlStorage(model);

        model.Element.Should().Be("edited");
        model.Should().BeEquivalentTo(roundTripped);
    }

    [Theory]
    [InlineData("application/xml", null, "application/xml")]
    [InlineData("application/json", null, "application/json")]
    [InlineData("application/xml", "application/json", "application/json")]
    [InlineData("application/json", "application/xml", "application/xml")]
    public void SerializeToStorage_PreparesModelOnlyWhenStoredAsXml(
        string allowedContentType,
        string? dataElementContentType,
        string expectedContentType
    )
    {
        var appModel = new Mock<IAppModel>();
        appModel.Setup(a => a.GetModelType(typeof(WithInitializer).FullName!)).Returns(typeof(WithInitializer));
        var dataType = new DataType
        {
            Id = "model",
            AllowedContentTypes = [allowedContentType],
            AppLogic = new ApplicationLogic { ClassRef = typeof(WithInitializer).FullName },
        };
        var dataElement = dataElementContentType is null
            ? null
            : new DataElement { Id = Guid.NewGuid().ToString(), ContentType = dataElementContentType };
        var model = new WithInitializer { Status = "draft" };

        var (_, contentType) = new ModelSerializationService(appModel.Object).SerializeToStorage(
            model,
            dataType,
            dataElement
        );

        contentType.Should().Be(expectedContentType);
        model.Status.Should().Be(expectedContentType == "application/xml" ? "new" : "draft");
    }

    public class OmittedStringWithSideEffect
    {
        [XmlIgnore]
        public int SetterCalls { get; private set; }

        private string? _status = "new";

        public string? Status
        {
            get => _status;
            set
            {
                SetterCalls++;
                _status = value;
            }
        }

        public bool ShouldSerializeStatus() => false;
    }

    [Fact]
    public void PrepareForStorage_OmittedStringWithMatchingValue_DoesNotRunSetter()
    {
        var model = new OmittedStringWithSideEffect();

        ObjectUtils.PrepareModelForXmlStorage(model);

        model.Status.Should().Be("new");
        model.SetterCalls.Should().Be(0);
    }

    public struct Counter
    {
        public Counter() => Number = 42;

        public int Number { get; set; }
    }

    public class WithoutParameterlessConstructorAndStruct(string note)
    {
        public string Note { get; set; } = note;

        public Counter Counter { get; set; } = new();

        public bool ShouldSerializeCounter() => false;
    }

    [Fact]
    public void PrepareForStorage_ShouldSerializeFalse_WithoutParameterlessConstructor_UsesZeroedStruct()
    {
        var model = new WithoutParameterlessConstructorAndStruct("note");
        model.Counter.Number.Should().Be(42);

        ObjectUtils.PrepareModelForXmlStorage(model);

        model.Counter.Number.Should().Be(0);
    }
}
