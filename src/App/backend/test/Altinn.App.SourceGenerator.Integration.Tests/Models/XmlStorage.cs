using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Xml.Serialization;

namespace Altinn.App.SourceGenerator.Integration.Tests.Models;

/// <summary>
/// A data model where storing as XML and reading back changes values: initializers, ShouldSerialize methods,
/// Specified members, [DefaultValue], setters with side effects, nil and [XmlText] values, [XmlIgnore] properties
/// that are not stored, lists that drop null items, and dates that drop the time.
/// </summary>
public class XmlStorage
{
    public string? Note { get; set; }

    public string? Status { get; set; } = "new";

    public bool ShouldSerializeStatus() => Note is not null;

    public XmlStorageChild? Child { get; set; } = new() { Value = "new" };

    public bool ShouldSerializeChild() => Note is not null;

    private string? _tracked = "new";
    private int _trackedSetterCalls;

    public string? Tracked
    {
        get => _tracked;
        set
        {
            _trackedSetterCalls++;
            _tracked = value;
        }
    }

    public bool ShouldSerializeTracked() => Note is not null;

    public int TrackedSetterCalls() => _trackedSetterCalls;

    [XmlIgnore]
    public int? Count { get; set; }

    [XmlAttribute("count")]
    public int CountXmlValue
    {
        get => Count ?? default;
        set => Count = value;
    }

    public bool ShouldSerializeCountXmlValue() => Count.HasValue;

    public string? Element { get; set; } = "new";

    [XmlAttribute("attribute")]
    public string? Attribute { get; set; } = "new";

    public XmlStorageText? Text { get; set; } = new();

    public int? NullableInt { get; set; } = 5;

    [XmlElement(IsNullable = true)]
    public string? Nillable { get; set; } = "new";

    public string? Plain { get; set; }

    public List<string>? List { get; set; }

    public List<string>? InitializedList { get; set; } = ["new"];

    [XmlElement("initializedElement")]
    public List<string>? InitializedElements { get; set; } = ["new"];

    public List<XmlStorageChild>? Rows { get; set; } = [new() { Value = "new" }];

    public bool ShouldSerializeRows() => Note is not null;

    public List<string>? OmittedList { get; set; } = ["new"];

    public bool ShouldSerializeOmittedList() => false;

    [XmlElement("flatRow")]
    public List<XmlStorageChild>? FlatRows { get; set; }

    [XmlElement("flatValue")]
    public List<string>? FlatValues { get; set; }

    [DefaultValue("default")]
    public string? WithDefault { get; set; } = "new";

    public int Number { get; set; } = 3;

    [XmlIgnore]
    public bool NumberSpecified { get; set; }

    public XmlStorageDecimal? Amount { get; set; }

    [XmlElement("day", DataType = "date")]
    public DateTime? Day { get; set; }

    [XmlAttribute("since", DataType = "date")]
    public DateTime Since { get; set; }
}

/// <summary>
/// Studio's XmlTextValueNullableHack, with an attribute that is not fixed, so the parent has no ShouldSerialize method
/// </summary>
public class XmlStorageDecimal
{
    [XmlAttribute("unit")]
    public string? Unit { get; set; }

    [XmlIgnore]
    public decimal? valueNullable { get; set; }

    [XmlText]
    public decimal value
    {
        get => valueNullable ?? default;
        set => valueNullable = value;
    }
}

public class XmlStorageChild
{
    public string? Value { get; set; }
}

public class XmlStorageText
{
    [XmlText]
    public string? Value { get; set; } = "new";

    [XmlAttribute("orid")]
    public string Orid => "30321";
}
