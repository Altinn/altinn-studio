using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.AppModel;
using FluentAssertions;
using Moq;

namespace Altinn.App.Core.Tests.Helpers;

/// <summary>
/// PrepareModelForXmlStorage must leave arrays as storing as XML and reading back would. The source generator does not
/// support arrays, so these run for the reflection preparation only.
/// </summary>
public class ObjectUtils_XmlArrayTests
{
    public class Child
    {
        public string? Value { get; set; }
    }

    public class ArrayModel
    {
        public string[]? Wrapped { get; set; }

        [XmlElement("flat")]
        public string[]? Flat { get; set; }

        [XmlElement("flatWithInitializer")]
        public string[]? FlatWithInitializer { get; set; } = ["new"];

        public Child?[]? WrappedChildren { get; set; }

        [XmlElement("flatChild")]
        public Child?[]? FlatChildren { get; set; }

        [XmlElement("number")]
        public int?[]? Numbers { get; set; }

        [XmlArray(IsNullable = true)]
        public string[]? Nillable { get; set; }

        public byte[]? Bytes { get; set; }
    }

    private static readonly Dictionary<string, Func<ArrayModel>> _cases = new()
    {
        ["new object"] = () => new ArrayModel(),
        ["null"] = () => new ArrayModel { FlatWithInitializer = null },
        ["empty"] = () =>
            new ArrayModel
            {
                Wrapped = [],
                Flat = [],
                FlatWithInitializer = [],
                WrappedChildren = [],
                FlatChildren = [],
                Numbers = [],
                Nillable = [],
                Bytes = [],
            },
        ["null items"] = () =>
            new ArrayModel
            {
                Wrapped = [null!, "a"],
                Flat = [null!, "a"],
                FlatWithInitializer = [null!],
                WrappedChildren = [null, new() { Value = "a" }],
                FlatChildren = [null, new() { Value = "a" }],
                Numbers = [null, 1],
                Nillable = [null!, "a"],
            },
        ["values"] = () =>
            new ArrayModel
            {
                Wrapped = ["a", " b "],
                Flat = ["a"],
                FlatWithInitializer = ["edited"],
                WrappedChildren = [new() { Value = "a" }],
                FlatChildren = [new() { Value = "" }],
                Numbers = [1, 2],
                Nillable = ["a"],
                Bytes = [1, 2, 3],
            },
    };

    public static TheoryData<string> Cases() => new(_cases.Keys);

    // Writes as ModelSerializationService does, without preparing the model
    private static byte[] Serialize(ArrayModel model)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.None,
        };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            new XmlSerializer(typeof(ArrayModel)).Serialize(writer, model);
        }
        return stream.ToArray();
    }

    private static ArrayModel Deserialize(byte[] xml) =>
        (ArrayModel)new ModelSerializationService(new Mock<IAppModel>().Object).DeserializeXml(xml, typeof(ArrayModel));

    private static string Json(ArrayModel model) => JsonSerializer.Serialize(model);

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesXmlRoundTrip(string caseName)
    {
        var readBack = Deserialize(Serialize(_cases[caseName]()));
        var model = _cases[caseName]();

        ObjectUtils.PrepareModelForXmlStorage(model);
        var stored = Serialize(model);

        Json(Deserialize(stored)).Should().Be(Json(readBack));
        Json(model).Should().Be(Json(readBack));

        // Preparing a prepared model changes nothing, so storing again gives the same XML
        ObjectUtils.PrepareModelForXmlStorage(model);
        Serialize(model).Should().Equal(stored);
    }

    [Fact]
    public void ReplacesInvalidXmlCharsInStringArrays()
    {
        var invalid = "a" + (char)1 + "b";
        var model = new ArrayModel { Wrapped = [invalid], Flat = [invalid] };

        ObjectUtils.PrepareModelForXmlStorage(model);

        // Without the replacement, XmlSerializer throws on the invalid character
        var expected = "a" + (char)0xFFFD + "b";
        model.Wrapped.Should().Equal(expected);
        model.Flat.Should().Equal(expected);
        Serialize(model);
    }
}
