using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Xml;
using System.Xml.Serialization;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.SourceGenerator.Integration.Tests.Models;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using Xunit;

namespace Altinn.App.SourceGenerator.Integration.Tests.UnitTest;

/// <summary>
/// PrepareModelForXmlStorage must leave the model as storing it as XML and reading it back would. Each case compares
/// it with a real XmlSerializer round trip, with the writer and reader settings storage uses, for both the reflection
/// and the source generated wrapper.
/// </summary>
public class TestPrepareModelForXmlStorage
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    // [XmlIgnore] properties are not stored, so the model in memory keeps their value whatever reading back gives
    private static readonly JsonSerializerOptions _storedValuesJsonOptions = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                typeInfo =>
                {
                    foreach (var property in typeInfo.Properties)
                    {
                        if (property.AttributeProvider?.IsDefined(typeof(XmlIgnoreAttribute), inherit: true) == true)
                        {
                            property.ShouldSerialize = (_, _) => false;
                        }
                    }
                },
            },
        },
    };

    private static readonly Dictionary<string, Func<XmlStorage>> _cases = new()
    {
        ["new object"] = () => new XmlStorage(),
        ["edited with note"] = () => Edited("note"),
        ["edited without note"] = () => Edited(null),
        ["null"] = () =>
            new XmlStorage
            {
                Status = null,
                Child = null,
                Tracked = null,
                Element = null,
                Attribute = null,
                Text = null,
                NullableInt = null,
                Nillable = null,
                InitializedList = null,
                InitializedElements = null,
                Rows = null,
                OmittedList = null,
                WithDefault = null,
                Amount = null,
                Day = null,
            },
        ["left out by Specified, DefaultValue and nil"] = () =>
            new XmlStorage
            {
                Note = "note",
                WithDefault = "default",
                Number = 7,
                NumberSpecified = false,
                Amount = new() { Unit = "kr" },
                FlatRows = [null!],
                FlatValues = [null!],
            },
        ["empty"] = () =>
            new XmlStorage
            {
                Note = "",
                Status = "",
                Element = "",
                Attribute = "",
                Text = new() { Value = "  " },
                Nillable = "",
                Plain = "",
                List = [],
                InitializedList = [],
                InitializedElements = [],
                Rows = [],
                OmittedList = [],
                FlatRows = [],
                FlatValues = [],
                WithDefault = "",
                Day = new DateTime(2024, 1, 2),
            },
    };

    private static XmlStorage Edited(string? note) =>
        new()
        {
            Note = note,
            Status = "edited",
            Child = new() { Value = "edited" },
            Tracked = "edited",
            Count = 3,
            Element = "edited",
            Attribute = "edited",
            Text = new() { Value = "edited" },
            NullableInt = 7,
            Nillable = "edited",
            Plain = "edited",
            List = ["edited"],
            InitializedList = ["edited"],
            InitializedElements = ["edited"],
            Rows = [new() { Value = "edited" }],
            OmittedList = ["edited"],
            FlatRows = [null!, new() { Value = "edited" }],
            FlatValues = [null!, " edited\r\nline\r", "  "],
            WithDefault = "edited",
            Number = 7,
            NumberSpecified = true,
            Amount = new() { Unit = "kr", valueNullable = 5 },
            Day = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Since = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Local),
        };

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in _cases.Keys)
        {
            data.Add(name, true);
            data.Add(name, false);
        }
        return data;
    }

    private static IFormDataWrapper Wrap(XmlStorage model, bool reflection) =>
        reflection
            ? new ReflectionFormDataWrapper(model, null!)
            : new Altinn_App_SourceGenerator_Integration_Tests_Models_XmlStorageFormDataWrapper(model, null!);

    private static XmlStorage XmlRoundTrip(XmlStorage model) => Deserialize(Serialize(model));

    // Writes as ModelSerializationService does, without preparing the model
    private static byte[] Serialize(XmlStorage model)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.None,
        };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            new XmlSerializer(typeof(XmlStorage)).Serialize(writer, model);
        }
        return stream.ToArray();
    }

    // Reads as storage does, which keeps line breaks and whitespace that XmlSerializer.Deserialize(Stream) normalizes
    private static XmlStorage Deserialize(ReadOnlySpan<byte> xml) =>
        (XmlStorage)new ModelSerializationService(new Mock<IAppModel>().Object).DeserializeXml(xml, typeof(XmlStorage));

    /// <summary>
    /// What storage does: prepare the model and write it
    /// </summary>
    private static byte[] Store(IFormDataWrapper wrapper)
    {
        wrapper.PrepareModelForXmlStorage();
        return Serialize(wrapper.BackingData<XmlStorage>());
    }

    /// <summary>
    /// The one known difference from a round trip: XmlSerializer reads a stored list into the list a new object has,
    /// after the initializer's items. Preparing keeps only the stored items, because adding the initializer's items
    /// would also store them, and serializing the same model would then not give the same XML.
    /// </summary>
    private static XmlStorage WithoutInitializerItemsInStoredLists(XmlStorage readBack, XmlStorage prepared)
    {
        var newObject = new XmlStorage();
        readBack.InitializedList!.RemoveRange(0, newObject.InitializedList!.Count);
        readBack.InitializedElements!.RemoveRange(0, newObject.InitializedElements!.Count);
        if (prepared.ShouldSerializeRows())
        {
            readBack.Rows!.RemoveRange(0, newObject.Rows!.Count);
        }
        return readBack;
    }

    // JSON keeps the order of list items, which is part of what a round trip changes
    private static void AssertSameValues(XmlStorage expected, XmlStorage actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected, _jsonOptions), JsonSerializer.Serialize(actual, _jsonOptions));

    private static void AssertSameStoredValues(XmlStorage expected, XmlStorage actual) =>
        Assert.Equal(
            JsonSerializer.Serialize(expected, _storedValuesJsonOptions),
            JsonSerializer.Serialize(actual, _storedValuesJsonOptions)
        );

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesXmlRoundTrip(string caseName, bool reflection)
    {
        var readBack = XmlRoundTrip(_cases[caseName]());
        var model = _cases[caseName]();

        var stored = Store(Wrap(model, reflection));

        // The stored XML reads back as the unprepared model's XML does
        AssertSameValues(readBack, Deserialize(stored));
        // The model in memory is what reading it back gives, except for the initializer's items in stored lists and
        // [XmlIgnore] properties
        AssertSameStoredValues(WithoutInitializerItemsInStoredLists(readBack, model), model);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void StoringAgain_GivesSameXml(string caseName, bool reflection)
    {
        // Change detection compares serialized bytes, so preparing a prepared model must not change it
        var wrapper = Wrap(_cases[caseName](), reflection);

        var first = Store(wrapper);
        var second = Store(wrapper);

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeftOutValueThatMatchesNewObject_DoesNotRunSetter(bool reflection)
    {
        var model = new XmlStorage();

        Store(Wrap(model, reflection));

        Assert.Equal("new", model.Tracked);
        Assert.Equal(0, model.TrackedSetterCalls());
        Assert.Null(model.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void XmlIgnoreProperties_KeepTheirValue(bool reflection)
    {
        var model = new XmlStorage
        {
            Count = 3,
            Number = 7,
            NumberSpecified = true,
            Amount = new() { Unit = "kr" },
        };

        Store(Wrap(model, reflection));

        // Reading back gives valueNullable == 0, from <Amount unit="kr">0</Amount>, but it is not stored
        Assert.Null(model.Amount!.valueNullable);
        Assert.Equal(3, model.Count);
        Assert.True(model.NumberSpecified);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void SerializeToStorage_PreparesThroughWrapper(string caseName, bool reflection)
    {
        var appModel = new Mock<IAppModel>();
        appModel.Setup(a => a.GetModelType(typeof(XmlStorage).FullName!)).Returns(typeof(XmlStorage));
        var serializer = new ModelSerializationService(appModel.Object);
        var dataType = new DataType
        {
            Id = "xmlStorage",
            AllowedContentTypes = ["application/xml"],
            AppLogic = new ApplicationLogic { ClassRef = typeof(XmlStorage).FullName },
        };
        var readBack = XmlRoundTrip(_cases[caseName]());
        var model = _cases[caseName]();
        IFormDataWrapper wrapper = reflection
            ? new ReflectionFormDataWrapper(model, dataType)
            : new Altinn_App_SourceGenerator_Integration_Tests_Models_XmlStorageFormDataWrapper(model, dataType);

        var (data, contentType) = serializer.SerializeToStorage(wrapper);
        var stored = serializer.DeserializeFromStorage(
            data.Span,
            dataType,
            new DataElement { Id = Guid.NewGuid().ToString(), ContentType = contentType }
        );

        AssertSameValues(readBack, Assert.IsType<XmlStorage>(stored));
        AssertSameStoredValues(WithoutInitializerItemsInStoredLists(readBack, model), model);
        Assert.Equal(data.ToArray(), serializer.SerializeToStorage(wrapper).data.ToArray());
    }
}
