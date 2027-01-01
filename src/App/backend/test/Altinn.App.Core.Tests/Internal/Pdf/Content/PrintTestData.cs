using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public sealed class Skjema
{
    [JsonPropertyName("navn")]
    public string? Navn { get; set; }

    [JsonPropertyName("tom")]
    public string? Tom { get; set; }

    [JsonPropertyName("dato")]
    public DateTime? Dato { get; set; }

    [JsonPropertyName("ja")]
    public bool? Ja { get; set; }

    [JsonPropertyName("personer")]
    public List<Person>? Personer { get; set; }

    [JsonPropertyName("filer")]
    public List<string>? Filer { get; set; }

    [JsonPropertyName("grupper")]
    public List<Gruppe>? Grupper { get; set; }
}

public sealed class Gruppe
{
    [JsonPropertyName("leder")]
    public string? Leder { get; set; }

    [JsonPropertyName("medlemmer")]
    public List<Person>? Medlemmer { get; set; }
}

public sealed class Person
{
    [JsonPropertyName("navn")]
    public string? Navn { get; set; }

    [JsonPropertyName("alder")]
    public int? Alder { get; set; }

    [JsonPropertyName("valgt")]
    public bool? Valgt { get; set; }
}

/// <summary>An entry in a subform.</summary>
public sealed class Underskjema
{
    [JsonPropertyName("fisk")]
    public string? Fisk { get; set; }

    [JsonPropertyName("fiskere")]
    public List<Person>? Fiskere { get; set; }
}
