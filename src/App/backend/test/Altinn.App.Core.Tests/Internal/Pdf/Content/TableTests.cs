using Altinn.App.Core.Internal.Pdf.Content;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What the tables of a repeating group and a grid contain, when parts of them are hidden or missing.</summary>
public class TableTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new()
    {
        Navn = "Kari",
        Personer = [new Person { Navn = "Kari", Alder = 40 }, new Person { Navn = "Ola", Alder = 30 }],
    };

    [Fact]
    public async Task GridRow_IsHiddenWithItsComponents_AndGreyWhenItIsReadOnly()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"g","type":"Grid","rows":[
                    {"readOnly":true,"cells":[{"text":"Bare tekst"},{"text":""}]},
                    {"cells":[{"text":"Skjult"},{"component":"skjult"}]},
                    {"cells":[{"text":"Halvt skjult"},{"component":"skjult"},{"component":"synlig"}]}]},
                {"id":"skjult","type":"Input","hidden":true,"dataModelBindings":{"simpleBinding":"navn"}},
                {"id":"synlig","type":"Input","dataModelBindings":{"simpleBinding":"navn"}}
                """
            )
            .Print(_data);

        AssertPrinted("[] table\n  |~ Bare tekst | \n  | Halvt skjult |  | Kari", pdf);
    }

    private const string GridWithAHiddenColumn = """
        {"id":"g","type":"Grid","rows":[
            {"header":true,"cells":[{"text":"A"},
                {"text":"B","columnOptions":{"width":"20%","hidden":["equals",["dataModel","navn"],"Kari"]}},
                {"text":"C","columnOptions":{"width":"30%","hidden":false}}]},
            {"header":true,"cells":[{"text":"Under A","columnOptions":{"hidden":true}},{"text":"Over B og C","cellStyle":{"colSpan":2}}]},
            {"cells":[{"text":"Rad"},{"component":"skjult"},{"component":"synlig"}]},
            {"cells":[{"text":"Sum","cellStyle":{"colSpan":2}},{"text":"3"}]}]},
        {"id":"skjult","type":"Input","textResourceBindings":{"title":"Skjult"},"dataModelBindings":{"simpleBinding":"tom"}},
        {"id":"synlig","type":"Input","textResourceBindings":{"title":"Synlig"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static PrintTestApp WithHiddenColumn(string? summary) =>
        new PrintTestApp()
            .WithPage("Side1", summary is null ? NameInput : GridWithAHiddenColumn)
            .WithPdfLayout(summary ?? GridWithAHiddenColumn);

    [Theory]
    [InlineData(null)]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"g"}}""")]
    public async Task ColumnThatTheFirstHeadingHides_IsNotInAnyRowOfAGrid(string? summary)
    {
        PdfDocument document = await WithHiddenColumn(summary).Build(_data);

        AssertPrinted(
            "[] table\n  = A | C\n  = Under A | Over B og C\n  | Rad | Kari\n  | Sum | 3",
            await WithHiddenColumn(summary).Print(new Skjema { Navn = "Kari", Tom = "hemmelig" })
        );
        double?[] widths = [.. Assert.IsType<Table>(Assert.Single(document.Blocks)).Widths!];
        Assert.Equal(Widths.WidenOuterColumns([null, Widths.GetColumnShare("30%")]), widths);
    }

    [Fact]
    public async Task ColumnThatTheFirstHeadingHides_IsNotInTheOlderSummaryOfAGrid() =>
        AssertPrinted(
            "[] OldSummary\n  [] GridAnswers\n    Synlig: Kari",
            await WithHiddenColumn("""{"id":"s","type":"Summary","componentRef":"g"}""")
                .Print(new Skjema { Navn = "Kari", Tom = "hemmelig" })
        );

    [Theory]
    [InlineData("", "")]
    [InlineData(""",{"text":"B"}""", "[] table\n  = B")]
    public async Task RowWithoutColumns_IsNotPrinted_NorAGridWithoutThem(string otherHeadings, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                $$"""
                {"id":"g","type":"Grid","rows":[
                    {"header":true,"cells":[{"text":"A","columnOptions":{"hidden":true} }{{otherHeadings}}]},
                    {"cells":[{"text":"Rad"}]}]}
                """
            )
            .Print(_data);

        AssertPrinted(expected, pdf);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"g"}}""")]
    public async Task HeadingInATable_IsAnOrdinaryText(string? summary)
    {
        const string grid = """
            {"id":"g","type":"Grid","rows":[{"cells":[{"component":"overskrift"},{"component":"felt"}]}]},
            {"id":"overskrift","type":"Heading","size":"L","textResourceBindings":{"title":"Inntekt"}},
            {"id":"felt","type":"Input","dataModelBindings":{"simpleBinding":"navn"}}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", summary is null ? NameInput : grid)
            .WithPdfLayout(summary ?? grid)
            .Print(_data);

        AssertPrinted("[] table\n  | Inntekt | Kari", pdf);
    }

    [Fact]
    public async Task LabelFrom_IsTheTitleOfAnyComponent_AlsoAHiddenOne()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"g","type":"Grid","rows":[{"cells":[{"labelFrom":"utenfor"},{"component":"felt"}]}]},
                {"id":"utenfor","type":"Paragraph","hidden":true,
                 "textResourceBindings":{"title":"Søker","tableTitle":"Kolonne","description":"Den som søker"}},
                {"id":"felt","type":"Input","dataModelBindings":{"simpleBinding":"navn"}}
                """
            )
            .Print(_data);

        AssertPrinted("[] table\n  | Søker (Den som søker) | Kari", pdf);
    }

    [Theory]
    [InlineData("""{"id":"c","type":"Address","dataModelBindings":{"address":"navn","zipCode":"tom"}}""", "Kari 0123")]
    [InlineData(
        """{"id":"c","type":"OrganizationLookup","dataModelBindings":{"orgnr":"tom","name":"navn"}}""",
        "0123, Kari"
    )]
    public async Task ComponentWithSeveralParts_IsOneTextInATable(string component, string expected)
    {
        string id = component.Contains("\"filer\"", StringComparison.Ordinal) ? "filer" : "c";
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"g","type":"Grid","rows":[{"cells":[{"component":"{{id}}"}]}]},{{component}}""")
            .Print(new Skjema { Navn = "Kari", Tom = "0123" });

        AssertPrinted($"[] table\n  | {expected}", pdf);
    }

    [Theory]
    [InlineData("PersonLookup", "\"ssn\":\"navn\",\"fullName\":\"tom\"", "010390 *****, Published")]
    public async Task AnswerInATable_HidesTheSameAsElsewhere_AndHasNoTitle(
        string type,
        string bindings,
        string expected
    )
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                $$"""
                {"id":"g","type":"Grid","rows":[{"cells":[{"component":"c"}]}]},
                {"id":"c","type":"{{type}}","textResourceBindings":{"title":"Tittel"},"dataModelBindings":{ {{bindings}} } }
                """
            )
            .Print(new Skjema { Navn = "01039012345", Tom = "Published" });

        AssertPrinted($"[] table\n  | {expected}", pdf);
    }

    [Fact]
    public async Task ComponentInATable_HasNoWidthOrPageBreaks()
    {
        string field = NameInput.Replace(
            "\"type\"",
            "\"grid\":{\"xs\":6},\"pageBreak\":{\"breakBefore\":\"always\"},\"type\"",
            StringComparison.Ordinal
        );
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout($$"""{"id":"g","type":"Grid","rows":[{"cells":[{"component":"navn"}]}]},{{field}}""")
            .Print(_data);

        AssertPrinted("[] table\n  | Kari", pdf);
    }

    [Fact]
    public async Task ComponentThatIsShownAsASummary_IsOnlyItsAnswerInATable()
    {
        string field = NameInput.Replace("\"type\"", "\"renderAsSummary\":true,\"type\"", StringComparison.Ordinal);
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout($$"""{"id":"g","type":"Grid","rows":[{"cells":[{"component":"navn"}]}]},{{field}}""")
            .Build(_data);

        TableRow row = Assert.Single(Assert.IsType<Table>(Assert.Single(document.Blocks)).Rows);
        Assert.Equal(new Field(null, null, new Value("Kari")), Assert.Single(Assert.Single(row.Cells).Blocks));
    }
}
