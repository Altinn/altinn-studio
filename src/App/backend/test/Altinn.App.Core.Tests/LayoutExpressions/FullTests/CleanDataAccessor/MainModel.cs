using System.Text.Json.Serialization;

namespace Altinn.App.Core.Tests.LayoutExpressions.FullTests.CleanDataAccessor;

public record MainModel
{
    [JsonPropertyName("HideMainTitle")]
    public bool? HideMainTitle { get; set; }

    [JsonPropertyName("MainTitle")]
    public string? MainTitle { get; set; }

    /// <summary>Hidden with the main title, but kept, since its component has removeWhenHidden: false</summary>
    [JsonPropertyName("KeptTitle")]
    public string? KeptTitle { get; set; }

    [JsonPropertyName("UnboundField")]
    public string? UnboundField { get; set; }

    [JsonPropertyName("HidePage1")]
    public bool? HidePage1 { get; set; }

    [JsonPropertyName("HideMainComponentGroup")]
    public bool? HideMainComponentGroup { get; set; }

    [JsonPropertyName("MainComponentGroup")]
    public List<MainComponentGroupItem?>? MainComponentGroup { get; set; }

    [JsonPropertyName("HideSubLayout")]
    public bool? HideSubLayout { get; set; }

    public record MainComponentGroupItem
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        [JsonPropertyName("Name")]
        public string? Name { get; set; }

        [JsonPropertyName("HideRow")]
        public bool? HideRow { get; set; }

        [JsonPropertyName("Description")]
        public string? Description { get; set; }

        [JsonPropertyName("HideName")]
        public bool? HideName { get; set; }
    }
}

public record SubModel
{
    [JsonPropertyName("HideSubPage")]
    public bool? HideSubPage { get; set; }

    [JsonPropertyName("HideSubPageTitle")]
    public bool? HideSubPageTitle { get; set; }

    [JsonPropertyName("SubPageTitle")]
    public string? SubPageTitle { get; set; }

    [JsonPropertyName("UnboundField")]
    public string? UnboundField { get; set; }

    [JsonPropertyName("HideSubComponentGroup")]
    public bool? HideSubComponentGroup { get; set; }

    [JsonPropertyName("SubComponentGroup")]
    public List<SubGroup?>? SubComponentGroup { get; set; }

    public record SubGroup
    {
        [JsonPropertyName("altinnRowId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Guid AltinnRowId { get; set; }

        [JsonPropertyName("HideRow")]
        public bool? HideRow { get; set; }

        [JsonPropertyName("HideName")]
        public bool? HideName { get; set; }

        [JsonPropertyName("Name")]
        public string? Name { get; set; }

        [JsonPropertyName("Description")]
        public string? Description { get; set; }
    }
}
