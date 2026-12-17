using System.Text.Json.Serialization;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CleanDataAccessor;

/// <summary>
/// A repeating group in a repeating group, and a second repeating group on the outer list (nestedLayout)
/// </summary>
public record NestedModel
{
    public bool? HidePage2 { get; set; }

    public List<OuterRow?>? Outer { get; set; }

    public record OuterRow
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        public string? Name { get; set; }
        public bool? HideRow { get; set; }
        public List<InnerRow?>? Inner { get; set; }
    }

    public record InnerRow
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        public string? Name { get; set; }
        public bool? HideRow { get; set; }
    }
}
