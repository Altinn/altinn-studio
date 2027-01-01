using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a document says that decides how it looks.</summary>
public class LookTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private const string Groups = """
        {"id":"ytre","type":"Group","textResourceBindings":{"title":"Ytre"},"children":["indre"]},
        {"id":"indre","type":"Group","textResourceBindings":{"title":"Indre"},"children":[]}
        """;

    private const string Table = """
        {"id":"tabell","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["person"]},
        {"id":"person","type":"Input","dataModelBindings":{"simpleBinding":"personer.navn"}}
        """;

    private const string Grid = """
        {"id":"rutenett","type":"Grid","rows":[{"cells":[{"component":"i-rutenett"}]}]},
        {"id":"i-rutenett","type":"Input","dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari", Personer = [new Person { Navn = "Kari" }] };

    [Theory]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"ytre"}}""", "Ytre 3, Indre 4")]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"indre"}}""", "Indre 3")]
    [InlineData("""{"id":"s","type":"Summary","componentRef":"valgt"}""", "Valgt 4")]
    [InlineData("""{"id":"s","type":"Summary","componentRef":"ytre","largeGroup":true}""", "Ytre 2, Indre 3")]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"valgt"}}""", "Valgt 5")]
    [InlineData(
        """
            {"id":"y","type":"Group","textResourceBindings":{"title":"Direkte"},"children":["i"]},
            {"id":"i","type":"Group","textResourceBindings":{"title":"Under"},"children":[]}
            """,
        "Direkte 2, Under 3"
    )]
    [InlineData("""{"id":"p","type":"PersonLookup","textResourceBindings":{"title":"Søker"}}""", "Søker 2")]
    [InlineData("""{"id":"a","type":"Accordion","textResourceBindings":{"title":"Mer"},"children":[]}""", "Mer 2")]
    [InlineData("""{"id":"v","type":"AttachmentList","textResourceBindings":{"title":"Vedlegg"}}""", "Vedlegg 2")]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"fangst"}}""", "Torsk 2")]
    public async Task Title_HasTheLevelThatTheAppGivesIt(string pdfLayout, string expected)
    {
        const string others = """
            {"id":"valgt","type":"Group","headingLevel":5,"textResourceBindings":{"title":"Valgt"},"children":[]},
            {"id":"fangst","type":"Subform","layoutSet":"Fangst","entryDisplayName":["dataModel","fisk"]}
            """;
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput, PrintTestApp.SubformFolder)
            .WithEntries(new Underskjema { Fisk = "Torsk" })
            .WithPage("Side1", $"{Groups},{others}")
            .WithPdfLayout(pdfLayout)
            .Build(_data);

        Assert.Equal(expected, string.Join(", ", GetTitles(document.Blocks)));

        static IEnumerable<string> GetTitles(IEnumerable<Block> blocks) =>
            blocks
                .OfType<Group>()
                .SelectMany(group =>
                    (group.Title is null ? Array.Empty<string>() : [$"{group.Title} {group.TitleLevel ?? 4}"]).Concat(
                        GetTitles(group.Blocks)
                    )
                );
    }

    [Theory]
    [InlineData("""{"id":"t","type":"Text","value":"1"}""", "Given, Beside")]
    [InlineData("""{"id":"t","type":"Text","value":"1","direction":"vertical"}""", "Given")]
    [InlineData("""{"id":"t","type":"TextArea","dataModelBindings":{"simpleBinding":"navn"}}""", "Asked")]
    [InlineData("""{"id":"t","type":"FileUpload"}""", "Upload")]
    [InlineData(
        """{"id":"s","type":"Summary2","isCompact":true,"target":{"type":"component","id":"opplasting"}}""",
        "Upload in CompactSummary"
    )]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"tekst"}}""", "Asked")]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"vannrett"}}""", "Asked, SameLine")]
    [InlineData(
        """{"id":"s","type":"Summary2","isCompact":false,"target":{"type":"component","id":"vannrett"}}""",
        "Asked"
    )]
    [InlineData(
        """{"id":"s","type":"Summary2","isCompact":true,"target":{"type":"component","id":"tekst"}}""",
        "Asked in CompactSummary"
    )]
    [InlineData("""{"id":"s","type":"Summary","componentRef":"navn"}""", "Asked in OldSummary")]
    [InlineData(
        """{"id":"s","type":"Summary","componentRef":"navn","display":{"hideBottomBorder":true}}""",
        "Asked in OldSummaryWithoutLines"
    )]
    [InlineData("""{"id":"s","type":"Summary","componentRef":"filer"}""", "Asked in OldSummary")]
    public async Task Field_SaysWhatItIsAndWhatItIsIn(string pdfLayout, string expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""{{NameInput}},{"id":"tekst","type":"Text","value":"1"},{"id":"vannrett","type":"Text","value":"1","direction":"horizontal"},{"id":"opplasting","type":"FileUpload"},{"id":"filer","type":"FileUpload"}"""
            )
            .WithUpload("filer", "a.pdf")
            .WithPdfLayout(pdfLayout)
            .Build(_data);

        Block block = Assert.Single(document.Blocks);
        string around = block is Group summary ? $" in {summary.Kind}" : "";
        var field = Assert.IsType<Field>(block is Group group ? Assert.Single(group.Blocks) : block);
        string placement = field.LabelPlacement is { } where ? $", {where}" : "";
        Assert.Equal(expected, $"{field.Kind}{placement}{around}");
    }

    [Theory]
    [InlineData(Table, "RepeatingGroup")]
    [InlineData(Grid, "Grid")]
    [InlineData("""{"id":"filer","type":"FileUpload"}""", "Files")]
    [InlineData("""{"id":"fangst","type":"Subform","layoutSet":"Fangst"}""", "Subform")]
    public async Task Table_SaysWhatKindItIs(string pdfLayout, string expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput, PrintTestApp.SubformFolder)
            .WithEntries(new Underskjema())
            .WithUpload("filer", "a.pdf")
            .WithPage("Side1", NameInput)
            .WithPdfLayout(pdfLayout)
            .Build(_data);

        Assert.Equal(expected, Assert.IsType<Table>(Assert.Single(document.Blocks)).Kind.ToString());
    }

    private const string NoticeText = "\"textResourceBindings\":{\"body\":\"Husk\"}";

    [Theory]
    [InlineData("""{"id":"n","type":"Panel","variant":"warning",""", "Panel warning, icon")]
    [InlineData("""{"id":"n","type":"Panel","severity":"danger",""", "Panel info, icon")]
    [InlineData("""{"id":"n","type":"Panel","showIcon":false,""", "Panel info")]
    [InlineData("""{"id":"n","type":"Panel","showIcon":"info",""", "Panel info, icon")]
    [InlineData("""{"id":"n","type":"Alert","severity":"danger",""", "Alert danger, icon")]
    public async Task Notice_IsAsImportantAsTheLayoutSays(string component, string expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(component + NoticeText + "}")
            .Build(_data);

        var notice = Assert.IsType<Notice>(Assert.Single(document.Blocks));
        Assert.Equal(expected, $"{notice.Kind} {notice.Severity}{(notice.HasNoIcon ? "" : ", icon")}");
    }

    [Theory]
    [InlineData("Panel", "\"variant\":\"warning\"", "Advarsel")]
    [InlineData("Panel", "\"variant\":\"error\"", "Feil")]
    [InlineData("Panel", "\"variant\":\"success\"", "Suksess")]
    [InlineData("Panel", "\"variant\":\"info\"", null)]
    [InlineData("Panel", "\"variant\":\"warning\",\"showIcon\":false", null)]
    [InlineData("Alert", "\"severity\":\"danger\"", "Feil")]
    public async Task Notice_SaysWhatItsIconMeans_UnlessItIsInformation(string type, string settings, string? expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"n","type":"{{type}}",{{settings}},{{NoticeText}} }""")
            .Build(_data);

        Assert.Equal(expected, Assert.IsType<Notice>(Assert.Single(document.Blocks)).IconAlt);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("\"grid\":{},", 12)]
    [InlineData("\"grid\":{\"xs\":6},", 6)]
    public async Task Notice_HasAWidthWhenItHasAGrid(string grid, int? expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"n","type":"Panel",{{grid}}{{NoticeText}} }""")
            .Build(_data);

        Assert.Equal(expected, Assert.IsType<Notice>(Assert.Single(document.Blocks)).Width);
    }

    [Theory]
    [InlineData("true", "Page", "Side1")]
    [InlineData("false", "OpenPage", null)]
    public async Task PageInASummary_SaysThatItIsOne(string isNamed, string expected, string? title)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"s","type":"Summary2","showPageInAccordion":{{isNamed}} }""")
            .Build(_data);

        var page = Assert.IsType<Group>(Assert.Single(Assert.IsType<Group>(Assert.Single(document.Blocks)).Blocks));
        Assert.Equal((expected, title), (page.Kind.ToString(), page.Title));
    }

    [Fact]
    public async Task PagesInAnAutomaticPdf_SayThatTheyAreSo()
    {
        PdfDocument document = await new PrintTestApp().WithPage("Side1", NameInput).Build(_data);

        Assert.Equal(GroupKind.OpenPage, document.Blocks.OfType<Group>().Last().Kind);
    }

    [Fact]
    public async Task Notice_IsAsWideAsItsInnerGrid()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"n","type":"Alert","grid":{"innerGrid":{"sm":8} },{{NoticeText}} }""")
            .Build(_data);

        // In a group of its own, since nothing else is to be beside it
        var group = Assert.IsType<Group>(Assert.Single(document.Blocks));
        Assert.Null(group.Width);
        Assert.Equal(8, Assert.Single(group.Blocks).Width);
    }

    [Theory]
    [InlineData("Panel")]
    [InlineData("Alert")]
    public async Task NoticeWithoutTexts_IsNotPrinted(string type)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"n","type":"{{type}}","textResourceBindings":{} }""")
            .Build(_data);

        Assert.Empty(document.Blocks);
    }

    [Theory]
    [InlineData("panel", "Panel")]
    [InlineData("indented", "Indented")]
    public async Task GroupInTheLayout_HasTheFrameThatItAsksFor(string indicator, string expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                $$"""{"id":"g","type":"Group","textResourceBindings":{"title":"G"},"groupingIndicator":"{{indicator}}","children":[]}"""
            )
            .Build(_data);

        Assert.Equal(expected, Assert.IsType<Group>(Assert.Single(document.Blocks)).Kind.ToString());
    }

    [Theory]
    [InlineData("ytre", "Ytre Plain, Midten Outlined, Trekkspill Accordion, I trekkspill Plain, Rader rows nested")]
    [InlineData("midten", "Midten Plain, Trekkspill Accordion, I trekkspill Plain, Rader rows nested")]
    [InlineData("alene", "Alene rows")]
    public async Task Frames_AreAroundGroupsInGroups_AndRowsInAnything(string target, string expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"ytre","type":"Group","textResourceBindings":{"title":"Ytre"},"children":["midten"]},
                {"id":"midten","type":"Group","textResourceBindings":{"title":"Midten"},"children":["trekkspill"]},
                {"id":"trekkspill","type":"Accordion","textResourceBindings":{"title":"Trekkspill"},"children":["gruppe","rader"]},
                {"id":"gruppe","type":"Group","textResourceBindings":{"title":"I trekkspill"},"children":["tekst"]},
                {"id":"tekst","type":"Paragraph","textResourceBindings":{"title":"Tekst"}},
                {"id":"rader","type":"RepeatingGroup","textResourceBindings":{"title":"Rader"},"dataModelBindings":{"group":"personer"},"children":[]},
                {"id":"alene","type":"RepeatingGroup","textResourceBindings":{"title":"Alene"},"dataModelBindings":{"group":"personer"},"children":[]}
                """
            )
            .WithPdfLayout($$"""{"id":"s","type":"Summary2","target":{"type":"component","id":"{{target}}"} }""")
            .Build(_data);

        Assert.Equal(expected, string.Join(", ", DescribeFrames(document.Blocks)));

        static IEnumerable<string> DescribeFrames(IEnumerable<Block> blocks) =>
            blocks.SelectMany(block =>
                block switch
                {
                    Group group => DescribeFrames(group.Blocks).Prepend($"{group.Title} {group.Kind}"),
                    Rows rows => [$"{rows.Title} rows{(rows.IsNested ? " nested" : "")}"],
                    _ => Enumerable.Empty<string>(),
                }
            );
    }

    [Fact]
    public async Task IndentedGroupInAnIndentedGroup_IsNotIndentedFurther()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"ytre","type":"Group","textResourceBindings":{"title":"Ytre"},"groupingIndicator":"indented","children":["indre"]},
                {"id":"indre","type":"Group","textResourceBindings":{"title":"Indre"},"groupingIndicator":"indented","children":[]}
                """
            )
            .Build(_data);

        var outer = Assert.IsType<Group>(Assert.Single(document.Blocks));
        var inner = Assert.IsType<Group>(Assert.Single(outer.Blocks));
        Assert.Equal((GroupKind.Indented, GroupKind.Plain), (outer.Kind, inner.Kind));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task FileInAnAttachmentList_LooksLikeALink_UnlessTheAppTurnsLinksOff(string links, bool expected)
    {
        PdfDocument document = await new PrintTestApp()
            .WithUpload("vedlegg", "a.pdf")
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"v","type":"AttachmentList","links":{{links}} }""")
            .Build(_data);

        var list = Assert.IsType<Group>(Assert.Single(document.Blocks));
        Assert.Equal(expected, Assert.IsType<Attachment>(Assert.Single(list.Blocks)).IsLink);
    }
}
