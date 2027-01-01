using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What expressions in a PDF can look up.</summary>
public class LookupTests
{
    private const string Input = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari" };

    private static string Text(string id, string expression) =>
        $$"""{"id":"{{id}}","type":"Paragraph","textResourceBindings":{"title":{{expression}}} }""";

    [Theory]
    [InlineData("""["formatDate","2026-09-18T11:00:00Z","dd.MM.yyyy HH:mm"]""", "18.09.2026 13:00")]
    [InlineData("""["formatDate","2026-12-25T23:30:00","dd.MM.yyyy HH:mm"]""", "25.12.2026 23:30")]
    [InlineData("""["compare","2026-12-25T23:30:00Z","isSameDay","2026-12-26T12:00:00Z"]""", "true")]
    [InlineData("""["compare","2026-12-25T12:00:00Z","isSameDay","2026-12-25T23:30:00Z"]""", "false")]
    public async Task Dates_AreInNorwegianTime_UnlessTheyHaveNoTimeZone(string expression, string expected)
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", Input)
            .WithPdfLayout(Text("a", $"""["concat",{expression}]"""));

        Assert.Equal(expected, (await app.Print(_data)).Trim());
    }

    [Fact]
    public async Task RowsHiddenByAnAnswerInThem_AreNotPrinted()
    {
        const string people = """
            {"id":"personer","type":"RepeatingGroup","hiddenRow":["equals",["component","person-navn"],"Eva"],
             "dataModelBindings":{"group":"personer"},"children":["person-navn"],"maxCount":9},
            {"id":"person-navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"personer.navn"}}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", people)
            .Print(new Skjema { Personer = [new Person { Navn = "Ola" }, new Person { Navn = "Eva" }] });

        Assert.Contains("Ola", pdf, StringComparison.Ordinal);
        Assert.DoesNotContain("Eva", pdf, StringComparison.Ordinal);
    }
}
