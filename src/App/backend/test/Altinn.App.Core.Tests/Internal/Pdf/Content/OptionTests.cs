using Altinn.App.Core.Internal.Pdf.Content;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>Which of the stored choices a PDF shows, and as what.</summary>
public class OptionTests
{
    private static Task<string> Print(string component, Skjema data) =>
        new PrintTestApp().WithPage("Side1", component).WithPdfLayout("""{"id":"s","type":"Summary2"}""").Print(data);

    [Theory]
    [InlineData("""["notEquals",["value"],"a"]""", "Andre")]
    [InlineData("""["notEquals",["value","label"],"Andre"]""", "Første")]
    [InlineData("""["equals",["dataModel","navn"],["value"]]""", "Andre")]
    [InlineData("""["finnes ikke"]""", "Første, Andre")]
    public async Task ChoiceThatTheAppFiltersOut_IsNotPrinted(string filter, string expected)
    {
        string pdf = await Print(
            $$"""
            {"id":"valg","type":"Checkboxes","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},
             "options":[{"value":"a","label":"Første"},{"value":"b","label":"Andre"}],"optionFilter":{{filter}} }
            """,
            new Skjema { Navn = "b", Tom = "a,b" }
        );

        AssertPrinted($"Valg: {expected}", pdf);
    }

    [Theory]
    [InlineData("Checkboxes", "", "a", "Valg: [x] Første [ ] Andre [ ] Tredje")]
    [InlineData("Checkboxes", "", null, "Valg: [ ] Første [ ] Andre [ ] Tredje")]
    [InlineData("RadioButtons", "", "b", "Valg: [ ] Første [x] Andre [ ] Tredje (one)")]
    [InlineData("RadioButtons", "\"layout\":\"row\",", "b", "Valg: [ ] Første [x] Andre [ ] Tredje (one) (row)")]
    [InlineData("Checkboxes", "\"sortOrder\":\"asc\",", "a", "Valg: [ ] Andre [x] Første [ ] Tredje")]
    [InlineData("Checkboxes", "\"sortOrder\":\"desc\",", "a", "Valg: [ ] Tredje [x] Første [ ] Andre")]
    [InlineData(
        "Checkboxes",
        "\"optionFilter\":[\"notEquals\",[\"value\"],\"c\"],",
        "a",
        "Valg: [x] Første [ ] Andre (row)"
    )]
    [InlineData(
        "Checkboxes",
        "\"optionFilter\":[\"notEquals\",[\"value\"],\"c\"],",
        "a,c",
        "Valg: [x] Første [ ] Andre (row)"
    )]
    [InlineData("Checkboxes", "", "a,x_1", @"Valg: [x] Første [ ] Andre [ ] Tredje [x] x\_1")]
    [InlineData("RadioButtons", "", "x_1", @"Valg: [ ] Første [ ] Andre [ ] Tredje [x] x\_1 (one)")]
    [InlineData("Dropdown", "", "a", "Valg: Første")]
    public async Task ChoicesInThePdfLayout_AreAllThere(string type, string settings, string? chosen, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(
                $$"""
                {"id":"valg","type":"{{type}}",{{settings}}"textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},
                 "options":[{"value":"a","label":"Første"},{"value":"b","label":"Andre"},{"value":"c","label":"Tredje"}]}
                """
            )
            .Print(new Skjema { Tom = chosen });

        AssertPrinted(expected, pdf);
    }

    [Theory]
    [InlineData("Checkboxes")]
    [InlineData("RadioButtons")]
    public async Task ChoicesInThePdfLayout_SayWhetherTheyAreChosen(string type)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(
                $$"""
                {"id":"valg","type":"{{type}}","dataModelBindings":{"simpleBinding":"tom"},"options":[{"value":"a","label":"Første"}]}
                """
            )
            .Build(new Skjema());

        var choices = Assert.IsType<Choices>(Assert.IsType<Field>(Assert.Single(document.Blocks)).Answer);
        Assert.Equal(("Valgt", "Ikke valgt"), (choices.ChosenAlt, choices.NotChosenAlt));
    }

    [Fact]
    public async Task ChoiceThatIsNotAnOption_IsLoggedOnce_WithoutTheAnswer()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(
                """
                {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["valg"]},
                {"id":"valg","type":"Checkboxes","dataModelBindings":{"simpleBinding":"personer.navn"},"options":[{"value":"a","label":"Første"}]}
                """
            );

        await app.Print(
            new Skjema { Personer = [new Person { Navn = "a,hemmelig" }, new Person { Navn = "hemmelig" }] }
        );

        string? warning = Assert.Single(app.Warnings);
        Assert.Contains("component valg", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("hemmelig", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"optionsId\":\"svar\"")]
    [InlineData("\"options\":[{\"value\":\"ja\",\"label\":\"Ja\"},{\"value\":null,\"label\":\"Vet ikke\"}]")]
    public async Task OptionWithoutAValue_IsStoredAsTheTextNull(string options)
    {
        string pdf = await new PrintTestApp()
            .WithOptions("svar", ("ja", "Ja"), (null, "Vet ikke"))
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(
                $$"""
                {"id":"valg","type":"RadioButtons","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},{{options}} },
                {"id":"s","type":"Summary2","target":{"type":"component","id":"valg"} },
                {"id":"t","type":"Text","value":["optionLabel","svar",["dataModel","tom"]]}
                """
            )
            .Print(new Skjema { Tom = "null" });

        AssertPrinted("Valg: [ ] Ja [x] Vet ikke (one) (row)\nValg: Vet ikke\n | Vet ikke", pdf);
    }

    [Theory]
    [InlineData("true", "", true, "Valg: [x]  (row)")]
    [InlineData("true", " ", true, "Valg: [x]  (row)")]
    [InlineData("true", "", false, "Valg: (Du har ikke lagt inn informasjon her)")]
    [InlineData("true", "", null, "Valg: (Du har ikke lagt inn informasjon her)")]
    [InlineData("false", "Nei", false, "Valg: Nei")]
    public async Task BoxWithoutAText_IsPrintedInASummaryWhenItIsTicked(
        string value,
        string label,
        bool? stored,
        string expected
    )
    {
        string pdf = await Print(
            $$"""
            {"id":"valg","type":"Checkboxes","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"ja"},
             "options":[{"value":{{value}},"label":"{{label}}"}]}
            """,
            new Skjema { Ja = stored }
        );

        AssertPrinted(expected, pdf);
    }

    [Theory]
    [InlineData(false, "| Kari | [ ]  (row)\n  | Ola | [x]  (row)")]
    [InlineData(true, "| Kari | \n  | Ola | [x]  (row)")]
    public async Task BoxWithoutAText_ShowsWhichRowsOfATableAreTicked(bool isSummary, string expected)
    {
        const string people = """
            {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["navn","valgt"]},
            {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"personer.navn"}},
            {"id":"valgt","type":"Checkboxes","textResourceBindings":{"title":"Valgt"},"dataModelBindings":{"simpleBinding":"personer.valgt"},
             "options":[{"value":true,"label":""}]}
            """;
        const string summary = """
            {"id":"s","type":"Summary2","target":{"type":"component","id":"personer"},"overrides":[{"componentId":"personer","display":"table"}]}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", isSummary ? people : """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(isSummary ? summary : people)
            .Print(new Skjema { Personer = [new Person { Navn = "Kari" }, new Person { Navn = "Ola", Valgt = true }] });

        AssertPrinted($"[] table\n  = Navn | Valgt\n  {expected}", pdf);
    }

    [Theory]
    [InlineData("Checkboxes", "a,b", "[x] Første [x] b (row)", "Første, b")]
    [InlineData("MultipleSelect", "b", "b", "b")]
    public async Task ChoiceWithoutALabelAmongOthers_IsPrintedAsItsValue(
        string type,
        string stored,
        string expectedInTheLayout,
        string expectedInASummary
    )
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(
                $$"""
                {"id":"valg","type":"{{type}}","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},
                 "options":[{"value":"a","label":"Første"},{"value":"b","label":""}]},
                {"id":"s","type":"Summary2","target":{"type":"component","id":"valg"} }
                """
            )
            .Print(new Skjema { Tom = stored });

        AssertPrinted($"Valg: {expectedInTheLayout}\nValg: {expectedInASummary}", pdf);
    }

    /// <summary>Conditions that ask for it are to give the same answer as in the form.</summary>
    [Theory]
    [InlineData("Checkboxes", "a,x_1", "[Første]")]
    [InlineData("Checkboxes", "a,10,01,2", "[To, Ti, Første, En]")]
    [InlineData("MultipleSelect", "a,x_1", "[Første]")]
    [InlineData("RadioButtons", "a", "[Første]")]
    [InlineData("RadioButtons", "x_1", "[x_1]")]
    [InlineData("RadioButtons", null, "[]")]
    [InlineData("Dropdown", "x_1", "[x_1]")]
    [InlineData("Option", "x_1", "[x_1]")]
    public async Task DisplayValueOfAChoice_IsTheOneInTheForm_AndIsNotLogged(
        string type,
        string? stored,
        string expected
    )
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {"id":"valg","type":"{{type}}","dataModelBindings":{"simpleBinding":"tom"},"value":["dataModel","tom"],
                 "options":[{"value":"01","label":"En"},{"value":"a","label":"Første"},{"value":"2","label":"To"},{"value":"10","label":"Ti"}]}
                """
            )
            .WithPdfLayout("""{"id":"svar","type":"Text","value":["concat","[",["displayValue","valg"],"]"]}""");

        string pdf = await app.Print(new Skjema { Tom = stored });

        AssertPrinted($" | {expected}", pdf);
        Assert.Empty(app.Warnings);
    }

    [Theory]
    [InlineData("Checkboxes", "a,false", "Første, false")]
    [InlineData("MultipleSelect", "false", "false")]
    public async Task TextThatSaysFalse_IsAChoice(string type, string stored, string expected)
    {
        string pdf = await Print(
            $$"""
            {"id":"valg","type":"{{type}}","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},
             "options":[{"value":"a","label":"Første"}]}
            """,
            new Skjema { Tom = stored }
        );

        AssertPrinted($"Valg: {expected}", pdf);
    }

    [Fact]
    public async Task BoxWithoutAText_IsPrintedAsItsValueBesideAChoiceThatIsNotAnOption()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPdfLayout(
                """
                {"id":"g","type":"Grid","rows":[{"cells":[{"component":"valg"}]}]},
                {"id":"valg","type":"Checkboxes","dataModelBindings":{"simpleBinding":"tom"},"options":[{"value":"a","label":""}]}
                """
            )
            .Print(new Skjema { Tom = "a,x" });

        AssertPrinted("[] table\n  | a, x", pdf);
    }

    /// <summary>Unlike a filtered one of several choices, as in the app.</summary>
    [Theory]
    [InlineData("Dropdown", "Andre")]
    [InlineData("RadioButtons", "Andre")]
    [InlineData("RadioButtons", "")]
    public async Task SingleChoiceThatTheAppFiltersOut_IsPrintedAsItsValue(string type, string otherLabel)
    {
        string pdf = await Print(
            $$"""
            {"id":"valg","type":"{{type}}","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},
             "options":[{"value":"a","label":"Første"},{"value":"b","label":"{{otherLabel}}"}],"optionFilter":["notEquals",["value"],"a"]}
            """,
            new Skjema { Tom = "a" }
        );

        AssertPrinted("Valg: a", pdf);
    }

    [Fact]
    public async Task ChoiceThatIsStoredTwice_IsPrintedOnce()
    {
        string pdf = await Print(
            """
            {"id":"valg","type":"Checkboxes","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"tom"},
             "options":[{"value":"a","label":"Første"},{"value":"b","label":"Andre"}]}
            """,
            new Skjema { Tom = "a,a,b" }
        );

        AssertPrinted("Valg: Første, Andre", pdf);
    }

    [Fact]
    public async Task ChoiceInARow_CanBeAmongTheRowsOfAnotherList()
    {
        string pdf = await Print(
            """
            {"id":"grupper","type":"RepeatingGroup","textResourceBindings":{"title":"Grupper"},"dataModelBindings":{"group":"grupper"},"children":["leder"]},
            {"id":"leder","type":"Dropdown","textResourceBindings":{"title":"Leder"},"dataModelBindings":{"simpleBinding":"grupper.leder"},
             "source":{"group":"personer","value":"personer[{0}].alder","label":["dataModel","personer.navn"]}}
            """,
            new Skjema
            {
                Grupper = [new Gruppe { Leder = "30" }, new Gruppe { Leder = "40" }],
                Personer = [new Person { Navn = "Kari", Alder = 40 }, new Person { Navn = "Ola", Alder = 30 }],
            }
        );

        AssertPrinted("[Grupper] rows\n  Leder: Ola\n  --\n  Leder: Kari", pdf);
    }

    [Fact]
    public async Task ChoiceInARow_CanBeAmongTheRowsInsideIt()
    {
        string pdf = await Print(
            """
            {"id":"grupper","type":"RepeatingGroup","textResourceBindings":{"title":"Grupper"},"dataModelBindings":{"group":"grupper"},"children":["leder"]},
            {"id":"leder","type":"Dropdown","textResourceBindings":{"title":"Leder"},"dataModelBindings":{"simpleBinding":"grupper.leder"},
             "source":{"group":"grupper[{0}].medlemmer","value":"grupper[{0}].medlemmer[{1}].alder","label":["dataModel","grupper.medlemmer.navn"]}}
            """,
            new Skjema
            {
                Grupper =
                [
                    new Gruppe { Leder = "40", Medlemmer = [new Person { Navn = "Kari", Alder = 40 }] },
                    new Gruppe { Leder = "40", Medlemmer = [new Person { Navn = "Ola", Alder = 40 }] },
                ],
            }
        );

        AssertPrinted("[Grupper] rows\n  Leder: Kari\n  --\n  Leder: Ola", pdf);
    }

    [Fact]
    public async Task UploadInARow_CanShareItsListWithTheOtherRows()
    {
        PrintTestApp app = new PrintTestApp()
            .WithUpload("opplasting", "a.pdf")
            .WithUpload("opplasting", "b.pdf")
            .WithUpload("andre", "c.pdf");
        string pdf = await app.WithPage(
                "Side1",
                """
                {"id":"personer","type":"RepeatingGroup","textResourceBindings":{"title":"Personer"},"dataModelBindings":{"group":"personer"},"children":["opplasting"]},
                {"id":"opplasting","type":"FileUpload","textResourceBindings":{"title":"Filer"},"dataModelBindings":{"list":"filer"}}
                """
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2"}""")
            .Print(
                new Skjema
                {
                    Personer = [new Person { Navn = "Kari" }, new Person { Navn = "Ola" }],
                    Filer = [GetUploadId(0), GetUploadId(2)],
                }
            );

        AssertPrinted(
            """
            [Personer] rows
              [Filer] table
                = Navn | Filstørrelse
                | a.pdf | 2,00 KB
              --
              [Filer] table
                = Navn | Filstørrelse
                | a.pdf | 2,00 KB
            """,
            pdf
        );
    }

    [Theory]
    [InlineData("""{"key":"start","value":1}""", "B, C")]
    [InlineData("""{"key":"stop","value":2}""", "A, B")]
    [InlineData("""{"key":"start","value":"1"},{"key":"stop","value":"2"}""", "B")]
    public async Task Likert_HasOnlyTheQuestionsOfItsFilter(string filter, string expected)
    {
        string pdf = await Print(
            $$"""
            {"id":"likert","type":"Likert","textResourceBindings":{"questions":["dataModel","personer.navn"]},
             "dataModelBindings":{"questions":"personer","answer":"personer.alder"},"filter":[{{filter}}],
             "options":[{"value":1,"label":"Ja"}]}
            """,
            new Skjema { Personer = [.. "ABC".Select(name => new Person { Navn = $"{name}", Alder = 1 })] }
        );

        AssertPrinted(string.Join("\n", expected.Split(", ").Select(name => $"{name}: Ja")), pdf);
    }

    [Fact]
    public async Task LongLabelOfASingleChoice_IsNotAList()
    {
        string label = new('x', 80);
        PdfDocument document = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {"id":"valg","type":"Dropdown","dataModelBindings":{"simpleBinding":"tom"},"options":[{"value":"a","label":"{{label}}"}]}
                """
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"valg"}}""")
            .Build(new Skjema { Tom = "a" });

        Assert.Equal(new Label(label), Assert.IsType<Field>(Assert.Single(document.Blocks)).Answer);
    }
}
