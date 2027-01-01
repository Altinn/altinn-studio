using Altinn.App.Core.Internal.Pdf.Content;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What the tables of a repeating group and a grid contain, when parts of them are hidden or missing.</summary>
public class TableTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private const string PersonFields = """
        {"id":"p-navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"personer.navn"}},
        {"id":"p-alder","type":"Input","textResourceBindings":{"title":"Alder"},"dataModelBindings":{"simpleBinding":"personer.alder"}},
        {"id":"p-knapp","type":"CustomButton","textResourceBindings":{"title":"Kopier"}},
        {"id":"p-overskrift","type":"Heading","textResourceBindings":{"title":["concat","Om ",["dataModel","personer.navn"]]}}
        """;

    private static readonly Skjema _data = new()
    {
        Navn = "Kari",
        Personer = [new Person { Navn = "Kari", Alder = 40 }, new Person { Navn = "Ola", Alder = 30 }],
    };

    private static string People(string settings) =>
        $$"""
            {"id":"personer","type":"RepeatingGroup","textResourceBindings":{"title":"Personer"},"dataModelBindings":{"group":"personer"},
             "children":["p-navn","p-alder","p-knapp","p-overskrift"],{{settings}} },{{PersonFields}}
            """;

    private static string SummaryOfPeople(string display) =>
        $$"""
            {"id":"s","type":"Summary2","target":{"type":"component","id":"personer"},
             "overrides":[{"componentId":"personer","display":"{{display}}"}]}
            """;

    private static Task<string> PrintSummary(string settings, string display = "table") =>
        new PrintTestApp()
            .WithPage("Side1", $"{NameInput},{People(settings)}")
            .WithPdfLayout(SummaryOfPeople(display))
            .Print(_data);

    [Fact]
    public async Task ExtraRows_LoseTheCellsInHiddenColumns()
    {
        string pdf = await PrintSummary(
            """
            "tableHeaders":["p-navn","p-alder"],"tableColumns":{"p-navn":{"hidden":true}},
            "rowsBefore":[{"cells":[{"text":"Over begge","cellStyle":{"colSpan":2}}]}],
            "rowsAfter":[{"readOnly":true,"cells":[{"text":"Skjult"},{"text":"Sum"}]}]
            """
        );

        AssertPrinted("[Personer] table\n  |! Over begge\n  = Alder\n  | 40\n  | 30\n  |! Sum", pdf);
    }

    [Fact]
    public async Task ColumnThatIsNamedTwice_IsShownOnce_WhereItIsNamedFirst()
    {
        string pdf = await PrintSummary(
            """
            "tableHeaders":["p-alder","p-navn","p-alder"],
            "rowsAfter":[{"cells":[{"text":"Sum"},{"text":"Alle"},{"text":"Utenfor"}]}]
            """
        );

        AssertPrinted(
            "[Personer] table\n  = Alder | Navn\n  | 40 | Kari\n  | 30 | Ola\n  |! Sum | Alle | Utenfor",
            pdf
        );
    }

    [Fact]
    public async Task HiddenColumns_AreNotInRowsBelowEachOtherEither()
    {
        string pdf = await PrintSummary("\"tableColumns\":{\"p-alder\":{\"hidden\":true}}", display: "full");

        AssertPrinted("[Personer] rows\n  Navn: Kari\n  #### Om Kari\n  --\n  Navn: Ola\n  #### Om Ola", pdf);
    }

    [Theory]
    [InlineData("\"rowsAfter\":[]", "= Navn\n  | Kari\n  | Ola")]
    [InlineData(
        "\"rowsAfter\":[{\"cells\":[null,{\"text\":\"Sum\"}]}]",
        "= Navn | Kopier\n  | Kari | \n  | Ola | \n  |!  | Sum"
    )]
    [InlineData("\"rowsAfter\":[{\"cells\":[null,{\"component\":\"p-knapp\"}]}]", "= Navn\n  | Kari\n  | Ola\n  |! ")]
    public async Task ColumnOfAButton_IsOnlyThereWithSomethingElseInIt(string extraRows, string expected)
    {
        string pdf = await PrintSummary($"\"tableHeaders\":[\"p-navn\",\"p-knapp\"],{extraRows}");

        AssertPrinted($"[Personer] table\n  {expected}", pdf);
    }

    /// <summary>Apps hide a component always to show its value in the form's table, but not in the open rows.</summary>
    [Theory]
    [InlineData("true", "", "40 | 30")]
    [InlineData(
        "true",
        ",\"edit\":{\"mode\":\"onlyTable\"},\"tableColumns\":{\"alder\":{\"editInTable\":false}}",
        "40 | 30"
    )]
    [InlineData("true", ",\"tableColumns\":{\"alder\":{\"editInTable\":true}}", " | ")]
    [InlineData("true", ",\"edit\":{\"mode\":\"onlyTable\"}", " | ")]
    [InlineData("""["equals",["dataModel","personer.navn"],"Ola"]""", "", "40 | ")]
    public async Task ColumnOfAHiddenComponent_HasAnswersWhenItIsOnlyForTheTable(
        string hidden,
        string settings,
        string expected
    )
    {
        string group = $$"""
            {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["alder"]{{settings}} },
            {"id":"alder","type":"Input","hidden":{{hidden}},"textResourceBindings":{"title":"Alder"},"dataModelBindings":{"simpleBinding":"personer.alder"} }
            """;
        string form = await new PrintTestApp().WithPage("Side1", NameInput).WithPdfLayout(group).Print(_data);
        string summary = await new PrintTestApp()
            .WithPage("Side1", group)
            .WithPdfLayout(SummaryOfPeople("table"))
            .Print(_data);

        string[] cells = expected.Split(" | ");
        string table = $"[] table\n  = Alder\n  | {cells[0]}\n  | {cells[1]}";
        AssertPrinted(table, form);
        AssertPrinted(table, summary);
    }

    [Fact]
    public async Task ColumnOfHiddenCheckboxes_HasTheRowsThatAreChecked()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"grupper"},"children":["valg"]},
                {"id":"valg","type":"Checkboxes","hidden":true,"textResourceBindings":{"title":"Valg"},
                 "dataModelBindings":{"group":"grupper.medlemmer","simpleBinding":"grupper.medlemmer.navn","checked":"grupper.medlemmer.valgt"},
                 "options":[{"value":"a","label":"Første"},{"value":"b","label":"Andre"}]}
                """
            )
            .WithPdfLayout(SummaryOfPeople("table"))
            .Print(
                new Skjema
                {
                    Grupper =
                    [
                        new Gruppe
                        {
                            Medlemmer =
                            [
                                new Person { Navn = "a", Valgt = true },
                                new Person { Navn = "b", Valgt = false },
                            ],
                        },
                    ],
                }
            );

        AssertPrinted("[] table\n  = Valg\n  | Første", pdf);
    }

    [Theory]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"personer"}}""")]
    [InlineData("""{"id":"s","type":"Summary","componentRef":"personer"}""")]
    public async Task HiddenComponent_IsNotInRowsBelowEachOther_AlsoWhenItIsInTheTable(string summary)
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["alder"]},
                {"id":"alder","type":"Input","hidden":true,"dataModelBindings":{"simpleBinding":"personer.alder"}}
                """
            )
            .WithPdfLayout(summary)
            .Print(_data);

        Assert.DoesNotContain("40", pdf, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        """[{"text":"Sum"},{"component":"navn"},{"text":"c"},{"text":"utenfor"}]""",
        "",
        "start end center start"
    )]
    [InlineData(
        """[{"text":"Sum","alignText":"center"},{"component":"navn","alignText":"left"}]""",
        "",
        "center start"
    )]
    [InlineData("""[{"text":"Sum"},{"labelFrom":"navn"}]""", "", "start end")]
    [InlineData("""[{"component":"navn","cellStyle":{"colSpan":2}},{"text":"c"}]""", "", "end center")]
    [InlineData("""[{"text":"Sum"},{"component":"navn"},{"text":"c"}]""", "p-navn", "end center")]
    [InlineData("""[{"component":"navn","cellStyle":{"colSpan":2}},{"text":"c"}]""", "p-alder", "start center")]
    public async Task CellInAnExtraRow_IsAlignedAsItsColumn_UnlessItHasAnAlignmentOfItsOwn(
        string cells,
        string hiddenColumn,
        string expected
    )
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", "")
            .WithPdfLayout(
                $"{NameInput},"
                    + People(
                        $$"""
                        "tableHeaders":["p-navn","p-alder","p-knapp"],
                        "tableColumns":{
                            "p-navn":{"hidden":{{(hiddenColumn == "p-navn" ? "true" : "false")}} },
                            "p-alder":{"alignText":"right","hidden":{{(
                            hiddenColumn == "p-alder" ? "true" : "false"
                        )}} },
                            "p-knapp":{"alignText":"center"} },
                        "rowsBefore":[{"cells":{{cells}} }],"rowsAfter":[{"cells":{{cells}} }]
                        """
                    )
            )
            .Build(_data);

        IReadOnlyList<TableRow> rows = Assert.Single(document.Blocks.OfType<Table>()).Rows;
        Assert.Equal((expected, expected), (GetAlignments(rows[0]), GetAlignments(rows[^1])));

        static string GetAlignments(TableRow row) =>
            string.Join(' ', row.Cells.Select(cell => $"{cell.Align}".ToLowerInvariant()));
    }

    [Fact]
    public async Task RowsBelowAHeadingInAnExtraRow_AreAlignedAsItsColumnOptionsSay()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                People(
                    """
                    "tableHeaders":["p-navn","p-alder"],"tableColumns":{"p-alder":{"alignText":"right"}},
                    "rowsAfter":[
                        {"header":true,"cells":[{"text":"A","columnOptions":{"alignText":"center"}},{"text":"B","columnOptions":{"width":"20%"}}]},
                        {"cells":[{"text":"a"},{"text":"b"}]}]
                    """
                )
            )
            .Build(_data);

        TableRow last = Assert.Single(document.Blocks.OfType<Table>()).Rows[^1];
        Assert.Equal([Alignment.Center, Alignment.End], last.Cells.Select(cell => cell.Align));
    }

    [Fact]
    public async Task RepeatingGroupWithOpenRows_IsNotATable()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(People("\"edit\":{\"mode\":\"showAll\"}"))
            .Print(_data);

        AssertPrinted(
            """
            [Personer] rows
              Navn: Kari
              Alder: 40
              #### Om Kari
              --
              Navn: Ola
              Alder: 30
              #### Om Ola
            """,
            pdf
        );
    }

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

    [Fact]
    public async Task ColumnThatTheExtraRowsHide_IsBlankInThem_AndStaysInTheRepeatingGroup() =>
        AssertPrinted(
            "[Personer] table\n  =! Over |  | \n  |! Sum |  | 70\n  = Navn | Alder | Kopier\n  | Kari | 40 | \n  | Ola | 30 | ",
            await PrintSummary(
                """
                "tableHeaders":["p-navn","p-alder","p-knapp"],
                "rowsBefore":[
                    {"header":true,"cells":[{"text":"Over"},{"text":"Skjult","columnOptions":{"hidden":true}},{"text":""}]},
                    {"cells":[{"text":"Sum"},{"text":"Skjult"},{"text":"70"}]}]
                """
            )
        );

    [Fact]
    public async Task CellOverColumnsThatAreAllHidden_IsBlank_AlsoWhenTheGroupHidesOneAndTheRowsTheOther() =>
        AssertPrinted(
            "[Personer] table\n  = Alder | Kopier\n  | 40 | \n  | 30 | \n  =!  | Over\n  |!  | Sum",
            await PrintSummary(
                """
                "tableHeaders":["p-navn","p-alder","p-knapp"],"tableColumns":{"p-navn":{"hidden":true}},
                "rowsAfter":[
                    {"header":true,"cells":[{"text":""},{"text":"Skjult","columnOptions":{"hidden":true}},{"text":"Over"}]},
                    {"cells":[{"text":"Skjult","cellStyle":{"colSpan":2}},{"text":"Sum"}]}]
                """
            )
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

    [Fact]
    public async Task ColumnTitleInASummary_HasTheHelpTextOfItsComponent()
    {
        const string people = """
            {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["alder"]},
            {"id":"alder","type":"Input","textResourceBindings":{"title":"Alder","description":"I hele år"},"dataModelBindings":{"simpleBinding":"personer.alder"}}
            """;
        string summary = await new PrintTestApp()
            .WithPage("Side1", people)
            .WithPdfLayout(SummaryOfPeople("table"))
            .Print(_data);
        string form = await new PrintTestApp().WithPage("Side1", NameInput).WithPdfLayout(people).Print(_data);

        AssertPrinted("[] table\n  = Alder (I hele år)\n  | 40\n  | 30", summary);
        AssertPrinted("[] table\n  = Alder\n  | 40\n  | 30", form);
    }

    [Theory]
    [InlineData("""{"id":"c","type":"Address","dataModelBindings":{"address":"navn","zipCode":"tom"}}""", "Kari 0123")]
    [InlineData(
        """{"id":"c","type":"OrganizationLookup","dataModelBindings":{"orgnr":"tom","name":"navn"}}""",
        "0123, Kari"
    )]
    [InlineData("""{"id":"filer","type":"FileUpload"}""", "a.pdf, b.pdf")]
    [InlineData("""{"id":"filer","type":"ImageUpload"}""", "a.pdf, b.pdf")]
    public async Task ComponentWithSeveralParts_IsOneTextInATable(string component, string expected)
    {
        string id = component.Contains("\"filer\"", StringComparison.Ordinal) ? "filer" : "c";
        string pdf = await new PrintTestApp()
            .WithUpload("filer", "a.pdf")
            .WithUpload("filer", "b.pdf")
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"g","type":"Grid","rows":[{"cells":[{"component":"{{id}}"}]}]},{{component}}""")
            .Print(new Skjema { Navn = "Kari", Tom = "0123" });

        AssertPrinted($"[] table\n  | {expected}", pdf);
    }

    [Theory]
    [InlineData("PersonLookup", "\"ssn\":\"navn\",\"fullName\":\"tom\"", "010390 *****, Published")]
    [InlineData(
        "BrokerFileTransfer",
        "\"fileTransferId\":\"navn\",\"fileTransferStatus\":\"tom\"",
        "Filen er sendt / Sendt (success), Formidlings-ID: 01039012345"
    )]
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
