using System.Text.Json.Serialization;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CleanDataAccessor;

/// <summary>
/// A list whose rows are only shown as group-backed Checkboxes, with a checked binding (checkboxLayout)
/// </summary>
public record CheckboxModel
{
    [JsonPropertyName("Items")]
    public List<Item?>? Items { get; set; }

    public record Item
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        [JsonPropertyName("Name")]
        public string? Name { get; set; }

        [JsonPropertyName("Selected")]
        public bool? Selected { get; set; }
    }
}
