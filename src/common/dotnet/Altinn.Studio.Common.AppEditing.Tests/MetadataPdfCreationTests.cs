using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.AppEditing.Tests;

using Assert = Xunit.Assert;

public sealed class MetadataPdfCreationTests
{
    [Fact]
    public void RemovesOnlyDeclarationsInMetadataAndDataTypes()
    {
        const string source = """
            {
              /* commented out
                "enablePdfCreation": true,
              */
              "dataTypes": [
                {"id":"a", "e\u006eablePdfCreation":/*note*/true, "maxCount":2},
                {"enablePdfCreation":false, "id":"b", "extra":{"enablePdfCreation":true}},
              ],
              "title": "\"enablePdfCreation\": true",
              "EnablePdfCreation": true
            }
            """;
        const string expected = """
            {
              /* commented out
                "enablePdfCreation": true,
              */
              "dataTypes": [
                {"id":"a", /*note*/ "maxCount":2},
                {"id":"b", "extra":{"enablePdfCreation":true}},
              ],
              "title": "\"enablePdfCreation\": true"
            }
            """;

        var updated = MetadataPdfCreation.Remove(Read(source));
        Assert.NotNull(updated);
        Assert.Equal(expected, updated);
        Assert.Same(updated, MetadataPdfCreation.Remove(Read(updated)));
    }

    [Theory]
    [InlineData("""{"enablePdfCreation":true,"dataTypes":[{"enablePdfCreation":false}]}""", """{"dataTypes":[{}]}""")]
    [InlineData("{\r\n  \"id\":\"a\",\r\n  \"enablePdfCreation\":true\r\n}\r\n", "{\r\n  \"id\":\"a\"\r\n}\r\n")]
    public void PreservesOtherPropertiesAndLineEndings(string source, string expected) =>
        Assert.Equal(expected, MetadataPdfCreation.Remove(Read(source)));

    [Theory]
    [InlineData("""{"enablePdfCreation":null}""")]
    [InlineData("""{"EnablePdfCreation":true,"enablePdfCreation":true}""")]
    [InlineData("""{"dataTypes":[{"enablePdfCreation":true},{"enablePdfCreation":"false"}]}""")]
    [InlineData("""{"dataTypes":[{"enablePdfCreation":false,"EnablePdfCreation":true}]}""")]
    [InlineData("""{"dataTypes":[],"dataTypes":[{"enablePdfCreation":false}]}""")]
    [InlineData("""{"dataTypes":{},"enablePdfCreation":false}""")]
    public void DeclinesTheWholeEditWhenAnyDeclarationIsAmbiguous(string source) =>
        Assert.Null(MetadataPdfCreation.Remove(Read(source)));

    private static MetadataBindings Read(string source) =>
        Assert.IsType<MetadataBindings>(MetadataBindings.Parse(source));
}
