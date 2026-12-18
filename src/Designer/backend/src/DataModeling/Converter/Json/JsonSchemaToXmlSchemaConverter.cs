using System.Xml.Schema;
using Altinn.Studio.DataModeling.Converter.Interfaces;
using Altinn.Studio.DataModeling.Converter.Json.Strategy;
using Altinn.Studio.DataModeling.Json;
using Json.Schema;

namespace Altinn.Studio.DataModeling.Converter.Json;

/// <summary>
/// Class for converting Json schema to Xml Schema
/// </summary>
public class JsonSchemaToXmlSchemaConverter : IJsonSchemaToXmlSchemaConverter
{
    private readonly IJsonSchemaNormalizer _normalizer;

    /// <summary>
    /// Creates an instance of this class providing a normalizer that normalizes and simplifies
    /// the json structure before converting it to a xml schema.
    /// </summary>
    public JsonSchemaToXmlSchemaConverter(IJsonSchemaNormalizer normalizer)
    {
        _normalizer = normalizer;
    }

    /// <inheritdoc/>
    public XmlSchema Convert(JsonSchema schema)
    {
        JsonSchema jsonSchema = _normalizer.Normalize(schema);
        IJsonSchemaConverterStrategy strategy = JsonSchemaConverterStrategyFactory.SelectStrategy(jsonSchema);
        JsonSchemaXsdMetadata metadata = strategy.GetAnalyzer().AnalyzeSchema(jsonSchema);
        return strategy.GetConverter().Convert(jsonSchema, metadata);
    }
}
