using System.Text.Json.Serialization;
#nullable disable
namespace Altinn.App.Core.Tests.Internal.Process.TestData;

public class DummyModel
{
    [JsonPropertyName("Submitter")]
    public string Submitter { get; set; }

    [JsonPropertyName("Amount")]
    public decimal Amount { get; set; }
}
