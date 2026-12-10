using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Newtonsoft.Json;

namespace Altinn.App.Models.RerunModel
{
    [XmlRoot(ElementName = "RerunModel")]
    public class RerunModel
    {
        [XmlElement("property3", Order = 1)]
        [JsonProperty("property3")]
        [JsonPropertyName("property3")]
        public string property3 { get; set; }
    }
}
