using Altinn.App.Core.Internal.Pdf.Content;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What the older Summary component does otherwise than Summary2.</summary>
public class OldSummaryTests
{
    private const string Fields = """
        {"id":"gruppe","type":"Group","textResourceBindings":{"title":"Gruppe"},"children":["overskrift","navn","personer","i-gruppe"]},
        {"id":"overskrift","type":"Heading","textResourceBindings":{"title":"Om deg"}},
        {"id":"navn","type":"Input","grid":{"xs":6},"textResourceBindings":{"title":"Navn","description":"Fullt navn"},"dataModelBindings":{"simpleBinding":"navn"}},
        {"id":"personer","type":"RepeatingGroup","textResourceBindings":{"title":"Personer"},"dataModelBindings":{"group":"personer"},"children":["person","indre"]},
        {"id":"person","type":"Input","textResourceBindings":{"title":"Person"},"dataModelBindings":{"simpleBinding":"personer.navn"}},
        {"id":"indre","type":"Group","textResourceBindings":{"title":"Indre"},"children":["alder"]},
        {"id":"alder","type":"Input","textResourceBindings":{"title":"Alder"},"dataModelBindings":{"simpleBinding":"personer.alder"}},
        {"id":"i-gruppe","type":"Group","textResourceBindings":{"title":"I gruppe"},"children":["tekst"]},
        {"id":"tekst","type":"Text","textResourceBindings":{"title":"Tekst"},"value":"1"},
        {"id":"valg","type":"Checkboxes","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},
         "options":[{"value":"a","label":"Første"},{"value":"b","label":"Andre"}]},
        {"id":"adresse","type":"Address","textResourceBindings":{"title":"Bosted"},"dataModelBindings":{"address":"navn","zipCode":"tom"}},
        {"id":"søker","type":"PersonLookup","textResourceBindings":{"title":"Søker"},"dataModelBindings":{"ssn":"navn","fullName":"tom"}},
        {"id":"filer","type":"FileUpload","textResourceBindings":{"title":"Filer"}},
        {"id":"rutenett","type":"Grid","textResourceBindings":{"title":"Rutenett"},
         "rows":[{"cells":[{"text":"Rad"},{"component":"i-rutenett"}]},{"cells":[{"text":"Rad 2"},{"component":"sist"}]}]},
        {"id":"i-rutenett","type":"Input","textResourceBindings":{"title":"I rutenett"},"dataModelBindings":{"simpleBinding":"navn"}},
        {"id":"sist","type":"Input","textResourceBindings":{"title":"Sist"},"dataModelBindings":{"simpleBinding":"tom"}}
        """;

    private static readonly Skjema _data = new()
    {
        Navn = "Kari",
        Tom = "a,b",
        Personer = [new Person { Navn = "Ola", Alder = 40 }],
    };

    private static PrintTestApp WithSummary(string id, string settings = "\"display\":{}") =>
        new PrintTestApp()
            .WithPage("Side1", Fields)
            .WithUpload("filer", "a.pdf")
            .WithUpload("filer", "b.pdf")
            .WithPdfLayout($$"""{"id":"s","type":"Summary","componentRef":"{{id}}",{{settings}} }""");

    [Theory]
    [InlineData("navn", "Navn: Kari")]
    [InlineData("valg", "Valg: Første + Andre")]
    [InlineData("adresse", "Bosted: Kari a,b")]
    [InlineData("søker", "[Søker]\n    Fødselsnummer: Kari\n    Navn: a,b")]
    [InlineData("filer", "Filer: a.pdf\nb.pdf")]
    [InlineData("rutenett", "[] GridAnswers\n    I rutenett: Kari\n    Sist: a,b")]
    [InlineData("gruppe", "[Gruppe] Box\n    Navn = Kari")]
    public async Task Answers_HaveOnlyTheirTitles(string id, string expected) =>
        AssertPrinted($"[] OldSummary\n  {expected}", await WithSummary(id).Print(_data));

    [Fact]
    public async Task Answer_HasNoHelpText()
    {
        PdfDocument document = await WithSummary("navn").Build(_data);

        Assert.Null(Assert.Single(GetFields(document.Blocks)).Description);
    }

    [Fact]
    public async Task LargeGroup_HasEverythingInTheForm_ButItsRowsHaveBoxes() =>
        AssertPrinted(
            """
            [] OldSummary
              [Gruppe]
                #### Om deg
                Navn: Kari
                [Personer]
                  Person: Ola
                  [Indre] Box
                    Alder = 40
                [I gruppe]
                  Tekst: 1
            """,
            await WithSummary("gruppe", "\"largeGroup\":true").Print(_data)
        );

    [Theory]
    [InlineData("Tabs", "tabs")]
    [InlineData("Cards", "cards")]
    public async Task GroupInTabsOrCards_HasEverythingInTheForm(string type, string parts)
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {"id":"deler","type":"{{type}}","{{parts}}":[{"id":"del","children":["gruppe"]}]},
                {{Fields}}
                """
            )
            .WithPdfLayout("""{"id":"s","type":"Summary","componentRef":"deler"}""")
            .Print(_data);

        AssertPrinted(
            """
            [] OldSummary
              [Gruppe]
                #### Om deg
                Navn: Kari
                [Personer]
                  Person: Ola
                  [Indre] Box
                    Alder = 40
                [I gruppe]
                  Tekst: 1
            """,
            pdf
        );
    }

    [Theory]
    [InlineData("", "", "[] OldSummary\n  [] rows\n    Navn: Kari\n    --\n    Navn: Ola")]
    [InlineData("Person", "", "[] OldSummary\n  [Person]\n    Navn: Kari\n  [Person]\n    Navn: Ola")]
    [InlineData(
        "Person",
        ",\"pageBreak\":{\"breakBefore\":\"always\"}",
        "[] OldSummary <- new page\n  [Person] <- new page\n    Navn: Kari\n  [Person] <- new page\n    Navn: Ola"
    )]
    [InlineData(
        "",
        ",\"pageBreak\":{\"breakBefore\":\"always\"}",
        "[] OldSummary <- new page\n  [] <- new page\n    Navn: Kari\n  [] <- new page\n    Navn: Ola"
    )]
    public async Task RowsOfALargeGroup_AreApart_WithItsTitleOrPageBreakOrElseALine(
        string title,
        string pageBreak,
        string expected
    )
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {"id":"personer","type":"RepeatingGroup","textResourceBindings":{"title":"{{title}}"},"dataModelBindings":{"group":"personer"},
                 "children":["person"]{{pageBreak}} },
                {"id":"person","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"personer.navn"} }
                """
            )
            .WithPdfLayout("""{"id":"s","type":"Summary","componentRef":"personer","largeGroup":true}""")
            .Print(new Skjema { Personer = [new Person { Navn = "Kari" }, new Person { Navn = "Ola" }] });

        AssertPrinted(expected, pdf);
    }

    [Fact]
    public async Task AnswersInARepeatingGroup_AreInABoxForEachRow() =>
        AssertPrinted(
            "[] OldSummary\n  [Personer]\n    [] Box\n      Person = Ola",
            await WithSummary("personer").Print(_data)
        );

    [Fact]
    public async Task ParagraphWithoutAText_TakesNoRoom_SinceComponentsAreNotBesideEachOther()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"gruppe","type":"Group","children":["tom","navn"]},
                {"id":"tom","type":"Paragraph","textResourceBindings":{"title":""},"grid":{"xs":6}},
                {"id":"navn","type":"Input","grid":{"xs":6},"textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
                """
            )
            .WithPdfLayout("""{"id":"s","type":"Summary","componentRef":"gruppe","largeGroup":true}""")
            .Print(_data);

        AssertPrinted("[] OldSummary\n  Navn: Kari", pdf);
    }

    [Fact]
    public async Task RepeatingGroupWithoutRows_HasNoLineBelowIt()
    {
        string pdf = await WithSummary("personer").Print(new Skjema());

        AssertPrinted(
            "[] OldSummary\n  [] OldSummaryWithoutLines\n    Personer: (Du har ikke lagt inn informasjon her)",
            pdf
        );
    }

    private static IEnumerable<Field> GetFields(IEnumerable<Block> blocks) =>
        blocks.SelectMany(block =>
            block switch
            {
                Group group => GetFields(group.Blocks),
                Field field => [field],
                _ => [],
            }
        );
}
