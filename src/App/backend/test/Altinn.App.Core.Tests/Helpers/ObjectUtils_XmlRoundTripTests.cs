using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.AppModel;
using FluentAssertions;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.Helpers;

/// <summary>
/// Compares PrepareModelForXmlStorage with storing the model as XML and reading it back, for ShouldSerialize lookups,
/// DefaultValue conversions, derived and generic types, and jagged arrays
/// </summary>
public class ObjectUtils_XmlRoundTripTests(ITestOutputHelper output)
{
    public enum Color
    {
        Red,
        Green,
        Blue,
    }

    public class Generic<T>
    {
        public T? Value { get; set; }

        [DefaultValue(5)]
        public T? WithDefault { get; set; }

        public List<T>? Items { get; set; }

        [XmlElement("flat")]
        public List<T>? FlatItems { get; set; }

        public bool Keep { get; set; }

        public bool ShouldSerializeValue() => Keep;
    }

    public class Leaf
    {
        [XmlText]
        public string? Text { get; set; }
    }

    private static string Dump(object? value, int depth = 0)
    {
        if (value is null)
        {
            return "null";
        }
        var type = value.GetType();
        if (value is string s)
        {
            return "\"" + string.Concat(s.Select(c => c < 32 || c > 126 ? $"\\u{(int)c:x4}" : c.ToString())) + "\"";
        }
        if (type.Namespace == "System" && value is not IEnumerable)
        {
            return $"{type.Name}:{Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)}";
        }
        if (depth > 10)
        {
            return "...";
        }
        if (value is IEnumerable items)
        {
            return $"{type.Name}[" + string.Join(",", items.Cast<object?>().Select(i => Dump(i, depth + 1))) + "]";
        }
        var sb = new StringBuilder(type.Name).Append('{');
        foreach (
            var prop in type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.GetIndexParameters().Length == 0)
                .OrderBy(p => p.Name)
                .ThenBy(p => p.DeclaringType?.Name)
        )
        {
            sb.Append($"{prop.DeclaringType?.Name}.{prop.Name}={Dump(prop.GetValue(value), depth + 1)};");
        }
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public).OrderBy(f => f.Name))
        {
            sb.Append($"{field.DeclaringType?.Name}.{field.Name}={Dump(field.GetValue(value), depth + 1)};");
        }
        return sb.Append('}').ToString();
    }

    private static byte[] Serialize(object model)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.None,
        };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            new XmlSerializer(model.GetType()).Serialize(writer, model);
        }
        return stream.ToArray();
    }

    private static object Deserialize(byte[] xml, Type type) =>
        new ModelSerializationService(new Mock<IAppModel>().Object).DeserializeXml(xml, type);

    private void AssertMatchesRoundTrip(Func<object> create)
    {
        var xml = Serialize(create());
        output.WriteLine(Encoding.UTF8.GetString(xml));
        var readBack = Deserialize(xml, create().GetType());
        var model = create();
        ObjectUtils.PrepareModelForXmlStorage(model);
        output.WriteLine("read back: " + Dump(readBack));
        output.WriteLine("prepared:  " + Dump(model));
        Dump(model).Should().Be(Dump(readBack));
    }

    public class HiddenShouldSerializeBase
    {
        public string? Value { get; set; } = "init";

        public bool ShouldSerializeValue() => true;
    }

    public class HiddenShouldSerializeModel : HiddenShouldSerializeBase
    {
        public new bool ShouldSerializeValue() => false;
    }

    public class HiddenShouldSerializeFalseBase
    {
        public string? Value { get; set; } = "init";

        public bool ShouldSerializeValue() => false;
    }

    public class HiddenShouldSerializeFalseModel : HiddenShouldSerializeFalseBase
    {
        public new bool ShouldSerializeValue() => true;
    }

    [Fact]
    public void RoundTrip_HiddenShouldSerialize_BaseFalse() =>
        AssertMatchesRoundTrip(() => new HiddenShouldSerializeFalseModel { Value = "x" });

    [Fact]
    public void RoundTrip_HiddenShouldSerialize() =>
        AssertMatchesRoundTrip(() => new HiddenShouldSerializeModel { Value = "x" });

    public class OverloadedShouldSerializeModel
    {
        public string? Value { get; set; } = "init";

        public bool ShouldSerializeValue() => false;

        public bool ShouldSerializeValue(int x) => true;
    }

    [Fact]
    public void RoundTrip_OverloadedShouldSerialize() =>
        AssertMatchesRoundTrip(() => new OverloadedShouldSerializeModel { Value = "x" });

    [Fact]
    public void RoundTrip_DerivedInBaseTypedProperty() =>
        AssertMatchesRoundTrip(() =>
            new ZooForXml
            {
                First = new DogForXml { Name = "rex", Bark = "loud" },
                Second = new AnimalForXml { Name = "generic" },
                All =
                [
                    new AnimalForXml { Name = "a" },
                    new DogForXml
                    {
                        Name = "d",
                        Bark = "b",
                        BarkSpecified = true,
                    },
                ],
            }
        );

    [XmlInclude(typeof(DogForXml))]
    public class AnimalForXml
    {
        public string? Name { get; set; } = "animal";

        public virtual bool ShouldSerializeName() => true;
    }

    public class DogForXml : AnimalForXml
    {
        public string? Bark { get; set; } = "woof";

        [XmlIgnore]
        public bool BarkSpecified { get; set; }

        public override bool ShouldSerializeName() => false;
    }

    public class ZooForXml
    {
        public AnimalForXml? First { get; set; }
        public AnimalForXml? Second { get; set; }
        public List<AnimalForXml>? All { get; set; }
    }

    [Fact]
    public void RoundTrip_Generic() =>
        AssertMatchesRoundTrip(() =>
            new Generic<int?>
            {
                Value = 3,
                WithDefault = 5,
                Items = [null, 1],
                FlatItems = [null, 1],
            }
        );

    [Fact]
    public void RoundTrip_GenericString() =>
        AssertMatchesRoundTrip(() =>
            new Generic<string>
            {
                Value = "x",
                WithDefault = "5",
                Items = [null!, "a"],
                FlatItems = [null!, "x"],
            }
        );

    public class JaggedModel
    {
        public string[][]? Jagged { get; set; }
        public Leaf[][]? JaggedLeaves { get; set; }
        public List<List<Leaf>>? Nested { get; set; }
    }

    [Fact]
    public void RoundTrip_JaggedArrays() =>
        AssertMatchesRoundTrip(() =>
            new JaggedModel
            {
                Jagged =
                [
                    ["a"],
                ],
                JaggedLeaves =
                [
                    [new Leaf { Text = " " }],
                ],
                Nested =
                [
                    [new Leaf { Text = " " }],
                ],
            }
        );

    public class DefaultNullableInt
    {
        [DefaultValue(5)]
        public int? Value { get; set; } = 1;
    }

    [Fact]
    public void RoundTrip_DefaultNullableInt() => AssertMatchesRoundTrip(() => new DefaultNullableInt { Value = 5 });

    public class DefaultInt
    {
        [DefaultValue(5)]
        public int Value { get; set; } = 1;
    }

    [Fact]
    public void RoundTrip_DefaultInt() => AssertMatchesRoundTrip(() => new DefaultInt { Value = 5 });

    public class DefaultLongFromInt
    {
        [DefaultValue(5)]
        public long Value { get; set; } = 1;
    }

    [Fact]
    public void RoundTrip_DefaultLongFromInt() => AssertMatchesRoundTrip(() => new DefaultLongFromInt { Value = 5 });

    public class DefaultEnumFromInt
    {
        [DefaultValue(1)]
        public Color Value { get; set; } = Color.Blue;
    }

    [Fact]
    public void RoundTrip_DefaultEnumFromInt() =>
        AssertMatchesRoundTrip(() => new DefaultEnumFromInt { Value = Color.Green });

    public class DefaultEnum
    {
        [DefaultValue(Color.Green)]
        public Color Value { get; set; } = Color.Blue;
    }

    [Fact]
    public void RoundTrip_DefaultEnum() => AssertMatchesRoundTrip(() => new DefaultEnum { Value = Color.Green });

    public class DefaultNullableEnum
    {
        [DefaultValue(Color.Green)]
        public Color? Value { get; set; } = Color.Blue;
    }

    [Fact]
    public void RoundTrip_DefaultNullableEnum() =>
        AssertMatchesRoundTrip(() => new DefaultNullableEnum { Value = Color.Green });

    public class DefaultDecimalTyped
    {
        [DefaultValue(typeof(decimal), "1.5")]
        public decimal Value { get; set; } = 1;
    }

    [Fact]
    public void RoundTrip_DefaultDecimalTyped() =>
        AssertMatchesRoundTrip(() => new DefaultDecimalTyped { Value = 1.5m });

    public class DefaultFloatFromDouble
    {
        [DefaultValue(1.5)]
        public float Value { get; set; } = 1;
    }

    [Fact]
    public void RoundTrip_DefaultFloatFromDouble() =>
        AssertMatchesRoundTrip(() => new DefaultFloatFromDouble { Value = 1.5f });

    public class DefaultNullableBool
    {
        [DefaultValue(true)]
        public bool? Value { get; set; } = null;
    }

    [Fact]
    public void RoundTrip_DefaultNullableBool() =>
        AssertMatchesRoundTrip(() => new DefaultNullableBool { Value = true });

    public class DefaultDoubleFromInt
    {
        [DefaultValue(5)]
        public double Value { get; set; } = 1;
    }

    [Fact]
    public void RoundTrip_DefaultDoubleFromInt() =>
        AssertMatchesRoundTrip(() => new DefaultDoubleFromInt { Value = 5 });

    public class DefaultNullableDecimalTyped
    {
        [DefaultValue(typeof(decimal), "1.5")]
        public decimal? Value { get; set; } = 1;
    }

    [Fact]
    public void RoundTrip_DefaultNullableDecimalTyped() =>
        AssertMatchesRoundTrip(() => new DefaultNullableDecimalTyped { Value = 1.5m });

    public class SharedListModel
    {
        public List<string> LeftOut { get; set; } = [];

        public bool ShouldSerializeLeftOut() => false;

        public List<string>? Written { get; set; }
    }

    [Fact]
    public void RoundTrip_ListLeftOutSharedWithAWrittenList()
    {
        var model = new SharedListModel();
        model.LeftOut.Add("payload");
        model.Written = model.LeftOut;

        ObjectUtils.PrepareModelForXmlStorage(model);

        model.LeftOut.Should().BeEmpty();
        model.Written.Should().Equal("payload");
    }

    public class WithRequiredMember
    {
        public required string? Name { get; set; }

        public Leaf? Child { get; set; } = new() { Text = "initial" };
    }

    [Fact]
    public void RoundTrip_TypeWithRequiredMembers() =>
        AssertMatchesRoundTrip(() => new WithRequiredMember { Name = "x", Child = null });
}
