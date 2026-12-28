using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Schema;
using Altinn.Studio.DataModeling.Converter.Xml;
using Altinn.Studio.DataModeling.Json.Formats;
using Altinn.Studio.DataModeling.Json.Keywords;
using Xunit;

namespace DataModeling.Tests.Converter.Xml;

public class FractionDigitsTests
{
    public FractionDigitsTests()
    {
        JsonSchemaKeywords.RegisterXsdKeywords();
        JsonSchemaFormats.RegisterFormats();
    }

    // fractionDigits n becomes a multipleOf of exactly 10^-n, for every n a decimal holds. A double holds few of those
    // powers of ten exactly, and from .NET 11 converting one to decimal gives its binary value.
    [Theory]
    [InlineData(0, "1")]
    [InlineData(2, "0.01")]
    [InlineData(15, "0.000000000000001")]
    [InlineData(23, "0.00000000000000000000001")]
    [InlineData(28, "0.0000000000000000000000000001")]
    public void FractionDigits_BecomesTheExactMultipleOf(int fractionDigits, string expected)
    {
        JsonNode multipleOf = Convert(fractionDigits);

        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), multipleOf.GetValue<decimal>());
    }

    // A decimal has no 10^-29, as it never had.
    [Fact]
    public void FractionDigits_PastWhatADecimalHolds_Overflows()
    {
        Assert.Throws<OverflowException>(() => Convert(29));
    }

    private static JsonNode Convert(int fractionDigits)
    {
        string xsd = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" elementFormDefault="qualified">
              <xs:element name="amount">
                <xs:simpleType>
                  <xs:restriction base="xs:decimal">
                    <xs:fractionDigits value="{fractionDigits}" />
                  </xs:restriction>
                </xs:simpleType>
              </xs:element>
            </xs:schema>
            """;
        using var reader = XmlReader.Create(new StringReader(xsd));
        var schemaSet = new XmlSchemaSet();
        schemaSet.Add(XmlSchema.Read(reader, (_, e) => throw e.Exception));
        schemaSet.Compile();
        XmlSchema schema = schemaSet.Schemas().Cast<XmlSchema>().Single();

        var jsonSchema = new XmlSchemaToJsonSchemaConverter().Convert(schema);

        JsonNode node = JsonNode.Parse(JsonSerializer.Serialize(jsonSchema));
        return Find(node, "multipleOf") ?? throw new InvalidOperationException($"No multipleOf in {node}");
    }

    private static JsonNode Find(JsonNode node, string name) =>
        node switch
        {
            JsonObject obj => obj[name] ?? obj.Select(p => Find(p.Value, name)).FirstOrDefault(n => n is not null),
            JsonArray array => array.Select(n => Find(n, name)).FirstOrDefault(n => n is not null),
            _ => null,
        };
}
