using System.Text.Json.Serialization;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CleanDataAccessor;

/// <summary>
/// The data of a task whose layout (crossLayout) shows the rows of another data type, <see cref="ExtraModel"/>
/// </summary>
public record CrossModel
{
    [JsonPropertyName("Title")]
    public string? Title { get; set; }
}

/// <summary>
/// Rows that a repeating group in another layout (crossLayout) binds to with its own data type
/// </summary>
public record ExtraModel
{
    [JsonPropertyName("Rows")]
    public List<Row?>? Rows { get; set; }

    public record Row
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
