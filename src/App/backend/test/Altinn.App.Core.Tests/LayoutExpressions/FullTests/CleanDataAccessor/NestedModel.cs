using System.Text.Json.Serialization;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CleanDataAccessor;

/// <summary>
/// A repeating group in a repeating group, and a second repeating group on the outer list (nestedLayout)
/// </summary>
public record NestedModel
{
    [JsonPropertyName("HidePage2")]
    public bool? HidePage2 { get; set; }

    [JsonPropertyName("Outer")]
    public List<OuterRow?>? Outer { get; set; }

    public record OuterRow
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        [JsonPropertyName("Name")]
        public string? Name { get; set; }

        [JsonPropertyName("HideRow")]
        public bool? HideRow { get; set; }

        [JsonPropertyName("Inner")]
        public List<InnerRow?>? Inner { get; set; }
    }

    public record InnerRow
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        [JsonPropertyName("Name")]
        public string? Name { get; set; }

        [JsonPropertyName("HideRow")]
        public bool? HideRow { get; set; }
    }
}
