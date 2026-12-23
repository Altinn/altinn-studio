using System.Collections.Generic;
using System.Xml.Serialization;

namespace Altinn.App.SourceGenerator.Integration.Tests.Models;

/// <summary>
/// A data model where storing as XML and reading back changes values: initializers, ShouldSerialize methods,
/// setters with side effects, nil and [XmlText] values and lists.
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
