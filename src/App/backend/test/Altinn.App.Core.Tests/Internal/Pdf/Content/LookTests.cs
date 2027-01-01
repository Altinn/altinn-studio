using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a document says that decides how it looks.</summary>
public class LookTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari", Personer = [new Person { Navn = "Kari" }] };

    [Theory]
    [InlineData("""{"id":"t","type":"Text","value":"1"}""", "Given, Beside")]
    [InlineData("""{"id":"t","type":"Text","value":"1","direction":"vertical"}""", "Given")]
    [InlineData("""{"id":"t","type":"TextArea","dataModelBindings":{"simpleBinding":"navn"}}""", "Asked")]
    public async Task Field_SaysWhatItIsAndWhatItIsIn(string pdfLayout, string expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""{{NameInput}},{"id":"tekst","type":"Text","value":"1"},{"id":"vannrett","type":"Text","value":"1","direction":"horizontal"}"""
            )
            .WithPdfLayout(pdfLayout)
            .Build(_data);

        Block block = Assert.Single(document.Blocks);
        string around = block is Group summary ? $" in {summary.Kind}" : "";
        var field = Assert.IsType<Field>(block is Group group ? Assert.Single(group.Blocks) : block);
        string placement = field.LabelPlacement is { } where ? $", {where}" : "";
        Assert.Equal(expected, $"{field.Kind}{placement}{around}");
    }

    [Fact]
    public async Task PagesInAnAutomaticPdf_SayThatTheyAreSo()
    {
        PdfDocument document = await new PrintTestApp().WithPage("Side1", NameInput).Build(_data);

        Assert.Equal(GroupKind.OpenPage, document.Blocks.OfType<Group>().Last().Kind);
    }
}
