using System.Globalization;
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;
using Moq;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a PDF contains when the task has a PDF layout of its own.</summary>
public class PdfLayoutTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private const string EmptyInput = """
        {"id":"tom","type":"Input","textResourceBindings":{"title":"Tom"},"dataModelBindings":{"simpleBinding":"tom"}}
        """;

    private const string People = """
        {"id":"personer","type":"RepeatingGroup","textResourceBindings":{"title":"Personer"},
         "dataModelBindings":{"group":"personer"},"children":["person-navn","person-alder"],"maxCount":9},
        {"id":"person-navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"personer.navn"}},
        {"id":"person-alder","type":"Input","textResourceBindings":{"title":"Alder"},"dataModelBindings":{"simpleBinding":"personer.alder"}}
        """;

    private const string LongChoices = """
        {"id":"flere","type":"MultipleSelect","textResourceBindings":{"title":"Flere"},"dataModelBindings":{"simpleBinding":"navn"},"optionsId":"lange"}
        """;

    private static Skjema Data => new() { Navn = "Kari" };

    private static Skjema TwoPeople =>
        new() { Personer = [new Person { Navn = "Kari", Alder = 40 }, new Person { Navn = "Ola" }] };

    [Fact]
    public async Task PrintsOnlyThePdfLayout()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout("""{"id":"tekst","type":"Paragraph","textResourceBindings":{"title":"Bare dette"}}""")
            .Print(Data);

        AssertPrinted("Bare dette", pdf);
    }

    [Fact]
    public async Task PdfLayoutThatDoesNotExist_StopsThePdf_AndIsNamed()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithSettings(settings => settings.Pages!.PdfLayoutName = "Finnes ikke");

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() => app.Build(Data));

        Assert.Contains("'Finnes ikke'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PdfLayoutWithoutFormData_IsNotCalledMissing()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPdfLayout(NameInput)
            .WithSettings(settings => settings.DefaultDataType = "underskjema");

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() => app.Build(Data));

        Assert.Equal("There is no form data for the PDF layout.", exception.Message);
    }

    [Fact]
    public async Task ButtonsAreNotPrinted()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout("""{"id":"neste","type":"NavigationButtons"},{"id":"send","type":"Button"}""")
            .WithPage("Side1", NameInput)
            .Print(Data);

        AssertPrinted("", pdf);
    }

    [Fact]
    public async Task WidthAndPageBreaksFollowTheLayout()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"a","type":"Paragraph","textResourceBindings":{"title":"A"},"grid":{"xs":12,"sm":6,"md":3}},
                {"id":"b","type":"Paragraph","textResourceBindings":{"title":"B"},"pageBreak":{"breakBefore":"always"}},
                {"id":"c","type":"Paragraph","textResourceBindings":{"title":"C"},"pageBreak":{"breakBefore":"auto","breakAfter":["if",["equals",1,1],"always"]}}
                """
            )
            .Print(Data);

        AssertPrinted(
            """
            A (6/12)
            B <- new page
            C -> new page
            """,
            pdf
        );
    }

    [Theory]
    [InlineData("""{"xs":1}""", " (1/12)")]
    [InlineData("""{"sm":12}""", " (12/12)")]
    [InlineData("""{"sm":"5"}""", " (5/12)")]
    [InlineData("""{"xs":6,"sm":null}""", " (6/12)")]
    [InlineData("""{"xs":6,"sm":"auto"}""", "")]
    [InlineData("""{"md":13,"lg":0,"labelGrid":{"sm":13}}""", "")]
    public async Task WidthThatTheFormAccepts_IsPrinted(string grid, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"a","type":"Paragraph","textResourceBindings":{"title":"A"},"grid":{{grid}} }""")
            .Print(Data);

        AssertPrinted("A" + expected, pdf);
    }

    [Fact]
    public async Task SummariesOfSingleFields_AreAsWideAsTheFields()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput.Replace("\"type\"", "\"grid\":{\"xs\":6},\"type\""))
            .WithPdfLayout(
                """
                {"id":"s1","type":"Summary2","target":{"type":"component","id":"navn"}},
                {"id":"s2","type":"Summary2","target":{"type":"component","id":"navn"},"grid":{"xs":3}},
                {"id":"s3","type":"Summary","componentRef":"navn"},
                {"id":"s4","type":"Summary2","isCompact":true,"target":{"type":"component","id":"navn"}}
                """
            )
            .Print(Data);

        AssertPrinted(
            "Navn: Kari (6/12)\nNavn: Kari (3/12)\n[] OldSummary\n  Navn: Kari\n[] CompactSummary (6/12)\n  Navn = Kari",
            pdf
        );
    }

    [Fact]
    public async Task InstanceInformation_HasItsTexts()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """{"id":"i","type":"InstanceInformation","textResourceBindings":{"title":"Om innsendingen"}}"""
            )
            .Print(Data);

        AssertPrinted("[Om innsendingen] AboutTheInstance\n  Facts", pdf);
    }

    [Fact]
    public async Task WhatHasNothingToShow_TakesNoRoom()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"p","type":"Paragraph","textResourceBindings":{"title":["dataModel","tom"]}},
                {"id":"g","type":"AccordionGroup","children":["a"]},
                {"id":"a","type":"Accordion","textResourceBindings":{"title":"A"},"hidden":true,"children":[]}
                """
            )
            .Build(Data);

        Assert.Empty(document.Blocks);
    }

    [Theory]
    [InlineData("Paragraph", "6", " (6/12)\nNavn: Kari (6/12)")]
    [InlineData("Paragraph", "12", "Navn: Kari (6/12)")]
    [InlineData("Paragraph", "null", "Navn: Kari (6/12)")]
    [InlineData("IFrame", "6", "Navn: Kari (6/12)")]
    public async Task ParagraphWithoutAText_TakesRoomBesideOtherComponents(string type, string width, string expected)
    {
        string components = $$"""
            {"id":"p","type":"{{type}}","textResourceBindings":{"title":" "},"grid":{"xs":{{width}} } },
            {{NameInput.Replace("\"type\"", "\"grid\":{\"xs\":6},\"type\"")}}
            """;
        string form = await new PrintTestApp().WithPage("Side1", EmptyInput).WithPdfLayout(components).Print(Data);
        string summary = await new PrintTestApp()
            .WithPage("Side1", components)
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"page","id":"Side1"}}""")
            .Print(Data);

        AssertPrinted(expected, form);
        AssertPrinted(expected, summary);
    }

    [Fact]
    public async Task ParagraphWithoutAText_TakesNoRoomWhenNothingIsBesideIt()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"ytre","type":"Group","children":["indre"]},
                {"id":"indre","type":"Group","children":["p","skjult"]},
                {"id":"p","type":"Paragraph","textResourceBindings":{"title":""},"grid":{"xs":6}},
                {"id":"skjult","type":"Input","hidden":true,"grid":{"xs":6},"dataModelBindings":{"simpleBinding":"navn"}}
                """
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"ytre"}}""")
            .Build(Data);

        Assert.Empty(document.Blocks);
    }

    [Fact]
    public async Task CustomComponent_IsLeftOutAndReported()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout("""{"id":"egen","type":"Custom","textResourceBindings":{"title":"Egen"}}""");

        PdfDocument document = await app.Build(Data);

        Assert.Empty(document.Blocks);
        Assert.Equal("egen", Assert.Single(app.CustomComponents));
    }

    [Fact]
    public async Task SummaryOfAPage_PrintsItsAnswers()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPage("Side2", EmptyInput)
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"page","id":"Side1"}}""")
            .Print(Data);

        AssertPrinted("Navn: Kari", pdf);
    }

    [Theory]
    [InlineData("""{"type":"layoutSet"}""")]
    [InlineData("null")]
    public async Task SummaryOfTheTask_PrintsEveryPage(string target)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPage("Side2", EmptyInput)
            .WithPdfLayout($$"""{"id":"s","type":"Summary2","target":{{target}} }""")
            .Print(Data);

        AssertPrinted(
            """
            Navn: Kari
            Tom: (Du har ikke lagt inn informasjon her)
            """,
            pdf
        );
    }

    [Fact]
    public async Task SummaryOfTheTask_WithPagesInAccordions_NamesThePages()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"layoutSet"},"showPageInAccordion":true}""")
            .Print(Data);

        AssertPrinted(
            """
            [Side1] Page
              Navn: Kari
            """,
            pdf
        );
    }

    [Fact]
    public async Task SummaryOfAnotherTask_PrintsThatTasksLayout()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", EmptyInput)
            .WithPage("Side1", NameInput, folder: "Task_0")
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"page","id":"Side1","taskId":"Task_0"}}""")
            .Print(Data);

        AssertPrinted("Navn: Kari", pdf);
    }

    [Fact]
    public async Task SummaryTitleReplacesTheTitle_ButOnlyInSummaries()
    {
        const string input = """
            "type":"Input","textResourceBindings":{"title":"Hva heter du?","summaryTitle":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", $$"""{"id":"navn",{{input}} }""")
            .WithPdfLayout(
                $$"""
                {"id":"direkte",{{input}} },
                {"id":"s","type":"Summary2","target":{"type":"component","id":"navn"} }
                """
            )
            .Print(Data);

        AssertPrinted(
            """
            Hva heter du?: Kari
            Navn: Kari
            """,
            pdf
        );
    }

    [Fact]
    public async Task OverrideForAComponent_WinsOverTheOneForItsType()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", $"{NameInput},{EmptyInput}")
            .WithPdfLayout(
                """
                {"id":"s","type":"Summary2","target":{"type":"page","id":"Side1"},"overrides":[
                    {"componentType":"Input","hidden":true,"emptyFieldText":"Ikke svart"},
                    {"componentId":"tom","hidden":false}]}
                """
            )
            .Print(Data);

        AssertPrinted("Tom: (Ikke svart)", pdf);
    }

    [Theory]
    [InlineData("", "Bilde: (Du har ikke lastet opp noe bilde)")]
    [InlineData("\"emptyFieldText\":\"Uten bilde\",", "Bilde: (Uten bilde)")]
    public async Task MissingImage_HasATextOfItsOwn_UnlessTheSummaryHasOne(string text, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"bilde","type":"ImageUpload","textResourceBindings":{"title":"Bilde"}}""")
            .WithPdfLayout(
                $$"""
                {"id":"s","type":"Summary2","target":{"type":"component","id":"bilde"},
                 "overrides":[{{{text}}"componentId":"bilde"}]}
                """
            )
            .Print(Data);

        AssertPrinted(expected, pdf);
    }

    [Fact]
    public async Task OverrideForAPage_HidesIt()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPage("Side2", EmptyInput)
            .WithPdfLayout(
                """{"id":"s","type":"Summary2","target":{"type":"layoutSet"},"overrides":[{"pageId":"Side2","hidden":true}]}"""
            )
            .Print(Data);

        AssertPrinted("Navn: Kari", pdf);
    }

    [Fact]
    public async Task HiddenAndExcludedComponents_AreNotInSummariesEither()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {{NameInput}},{{EmptyInput}},
                {"id":"skjult","type":"Paragraph","textResourceBindings":{"title":"Skjult"},"hidden":["equals",["dataModel","navn"],"Kari"]}
                """
            )
            .WithSettings(settings => settings.Components!.ExcludeFromPdf = ["tom"])
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"page","id":"Side1"}}""")
            .Print(Data);

        AssertPrinted("Navn: Kari", pdf);
    }

    [Fact]
    public async Task HideEmptyFields_KeepsRequiredAndForcedFields_AndHidesPagesWithoutAnswers()
    {
        const string heading = """{"id":"tittel","type":"Heading","textResourceBindings":{"title":"Tom side"}}""";
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {{NameInput}},{{EmptyInput}},
                {"id":"krav","type":"Input","textResourceBindings":{"title":"Påkrevd"},"dataModelBindings":{"simpleBinding":"tom"},"required":true},
                {"id":"tvang","type":"Input","textResourceBindings":{"title":"Alltid"},"dataModelBindings":{"simpleBinding":"tom"},"forceShowInSummary":true},
                {"id":"filer","type":"FileUpload","textResourceBindings":{"title":"Filer"},"minNumberOfAttachments":1}
                """
            )
            .WithPage("Side2", $"{heading},{EmptyInput.Replace("\"tom\",\"type\"", "\"tom2\",\"type\"")}")
            .WithPage(
                "Side3",
                """{"id":"krav2","type":"Input","textResourceBindings":{"title":"Alene"},"dataModelBindings":{"simpleBinding":"tom"},"required":true}"""
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"layoutSet"},"hideEmptyFields":true}""")
            .Print(Data);

        AssertPrinted(
            """
            Navn: Kari
            Påkrevd: (Du har ikke lagt inn informasjon her)
            Alltid: (Du har ikke lagt inn informasjon her)
            Filer: (Du har ikke lagt inn informasjon her)
            Alene: (Du har ikke lagt inn informasjon her)
            """,
            pdf
        );
    }

    [Theory]
    [InlineData(
        "full",
        "[Personer] rows\n  Navn: Kari\n  Alder: 40\n  --\n  Navn: Ola\n  Alder: (Du har ikke lagt inn informasjon her)"
    )]
    [InlineData("table", "[Personer] table\n  = Navn | Alder\n  | Kari | 40\n  | Ola | ")]
    public async Task SummaryOfARepeatingGroup_FollowsItsDisplay(string display, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", People)
            .WithPdfLayout(
                $$"""
                {"id":"s","type":"Summary2","target":{"type":"component","id":"personer"},
                 "overrides":[{"componentId":"personer","display":"{{display}}"}]}
                """
            )
            .Print(TwoPeople);

        AssertPrinted(expected, pdf);
    }

    [Theory]
    [InlineData("""{"showInExpandedEdit":false}""", "popup", false)]
    [InlineData("""{"showInExpandedEdit":false,"editInTable":true}""", "popup", true)]
    [InlineData("""{"showInExpandedEdit":false}""", "onlyTable", true)]
    [InlineData("""{"showInExpandedEdit":true}""", "popup", true)]
    public async Task SummaryOfARepeatingGroup_LeavesOutWhatTheUserNeverSees(string column, string mode, bool isShown)
    {
        string group = People.Replace(
            "\"maxCount\":9",
            $$"""
            "maxCount":9,"tableColumns":{"person-alder":{{column}}},"edit":{"mode":"{{mode}}"}
            """
        );
        string pdf = await new PrintTestApp()
            .WithPage("Side1", group)
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"personer"}}""")
            .Print(TwoPeople);

        Assert.Equal(isShown, pdf.Contains("Alder: 40"));
        Assert.Contains("Navn: Kari", pdf);
    }

    [Theory]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"person-alder"}}""", "false", "")]
    [InlineData("""{"id":"s","type":"Summary","componentRef":"person-alder"}""", "false", "")]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"i-gruppe"}}""", "false", "")]
    [InlineData(
        """{"id":"s","type":"Summary2","target":{"type":"component","id":"person-alder"}}""",
        "true",
        "Alder: 40"
    )]
    public async Task SummaryOfAFieldInARow_IsLeftOutWhenTheUserNeverSeesTheField(
        string summary,
        string showInExpandedEdit,
        string expected
    )
    {
        string group = $$$"""
            {"id":"i-skjema","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["person-alder","gruppe"],
             "tableColumns":{"person-alder":{"showInExpandedEdit":{{{showInExpandedEdit}}} },"gruppe":{"showInExpandedEdit":false} } },
            {"id":"person-alder","type":"Input","textResourceBindings":{"title":"Alder"},"dataModelBindings":{"simpleBinding":"personer.alder"}},
            {"id":"gruppe","type":"Group","children":["i-gruppe"]},
            {"id":"i-gruppe","type":"Input","textResourceBindings":{"title":"I gruppen"},"dataModelBindings":{"simpleBinding":"personer.navn"}}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", group)
            .WithPdfLayout(
                $$"""
                {"id":"i-pdf","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["s"],"edit":{"mode":"showAll"} },
                {{summary}}
                """
            )
            .Print(new Skjema { Personer = [new Person { Navn = "Kari", Alder = 40 }] });

        Assert.Equal(expected.Length > 0, pdf.Contains("Alder"));
        Assert.Contains(expected, pdf);
        Assert.DoesNotContain("I gruppen", pdf);
    }

    [Fact]
    public async Task RepeatingGroupInThePdfLayout_IsATableWithTheChosenColumnsAndExtraRows()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                People.Replace(
                    "\"maxCount\":9",
                    """
                    "maxCount":9,"tableHeaders":["person-alder","person-navn"],
                    "rowsBefore":[{"header":true,"cells":[{"text":"Begge","cellStyle":{"colSpan":2}}]}],
                    "rowsAfter":[{"cells":[null,{"text":"Slutt"}]}]
                    """
                )
            )
            .Print(TwoPeople);

        AssertPrinted(
            """
            [Personer] table
              =! Begge <2 columns>
              = Alder | Navn
              | 40 | Kari
              |  | Ola
              |!  | Slutt
            """,
            pdf
        );
    }

    [Theory]
    [InlineData("\"largeGroup\":true", "[] OldSummary\n  [Personer]\n    Navn: Kari\n  [Personer]\n    Navn: Ola")]
    [InlineData(
        "\"largeGroup\":false",
        "[] OldSummary\n  [Personer]\n    [] Box\n      Navn = Kari\n    [] Box\n      Navn = Ola"
    )]
    public async Task OldSummaryOfARepeatingGroup_IsCompactUnlessLarge_AndLeavesOutExcludedChildren(
        string size,
        string expected
    )
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", People)
            .WithPdfLayout(
                $$"""{"id":"s","type":"Summary","componentRef":"personer",{{size}},"excludedChildren":["person-alder"]}"""
            )
            .Print(TwoPeople);

        AssertPrinted(expected, pdf);
    }

    [Fact]
    public async Task Choices_ShowTheirLabels_AndUnknownValuesAsTheyAre()
    {
        string pdf = await new PrintTestApp()
            .WithOptions("byer", ("1", "Oslo"), ("2", "Bergen"))
            .WithPage("Side1", EmptyInput)
            .WithPdfLayout(
                """
                {"id":"en","type":"Dropdown","textResourceBindings":{"title":"Én"},"dataModelBindings":{"simpleBinding":"navn"},"optionsId":"byer"},
                {"id":"flere","type":"MultipleSelect","textResourceBindings":{"title":"Flere"},"dataModelBindings":{"simpleBinding":"tom"},"optionsId":"byer"}
                """
            )
            .Print(new Skjema { Navn = "9", Tom = "2,1,9" });

        AssertPrinted(
            """
            Én: 9
            Flere: Bergen, Oslo, 9
            """,
            pdf
        );
    }

    [Fact]
    public async Task ChoiceAmongTheRowsOfAGroup_ShowsTheRowsLabel()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"hvem","type":"Dropdown","textResourceBindings":{"title":"Hvem"},"dataModelBindings":{"simpleBinding":"navn"},
                 "source":{"group":"personer","value":"personer[{0}].alder","label":["concat","Person ",["dataModel","personer.navn"]]}}
                """
            )
            .Print(new Skjema { Navn = "40", Personer = TwoPeople.Personer });

        AssertPrinted("Hvem: Person Kari", pdf);
    }

    [Fact]
    public async Task SummaryOfAComponent_KeepsTheComponentsPageBreak()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput.Replace("\"type\"", "\"pageBreak\":{\"breakBefore\":\"always\"},\"type\""))
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"navn"}}""")
            .Print(Data);

        AssertPrinted("Navn: Kari <- new page", pdf);
    }

    [Fact]
    public async Task HiddenAndExcludedColumns_AreNotInTables()
    {
        string people = People
            .Replace("\"maxCount\":9", "\"maxCount\":9,\"tableColumns\":{\"person-alder\":{\"hidden\":true}}")
            .Replace("""person-alder"]""", """person-alder","person-ekstra"]""");
        const string extra = """
            {"id":"person-ekstra","type":"Input","textResourceBindings":{"title":"Ekstra"},"dataModelBindings":{"simpleBinding":"personer.navn"}}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", $"{people},{extra}")
            .WithSettings(settings => settings.Components!.ExcludeFromPdf = ["person-ekstra"])
            .WithPdfLayout(
                """
                {"id":"s","type":"Summary2","target":{"type":"component","id":"personer"},
                 "overrides":[{"componentId":"personer","display":"table"}]}
                """
            )
            .Print(TwoPeople);

        AssertPrinted("[Personer] table\n  = Navn\n  | Kari\n  | Ola", pdf);
    }

    [Theory]
    [InlineData(false, "[] table\n  | Navn | Kari\n  | Tom | ")]
    [InlineData(true, "[] table\n  | Navn | Kari")]
    public async Task SummaryOfAGrid_HidesRowsWithoutAnswersWhenAsked(bool hideEmptyRows, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {"id":"rutenett","type":"Grid","rows":[
                    {"cells":[{"labelFrom":"navn"},{"component":"navn"}]},
                    {"cells":[{"labelFrom":"tom"},{"component":"tom"}]}]},
                {{NameInput}},{{EmptyInput}}
                """
            )
            .WithPdfLayout(
                $$"""
                {"id":"s","type":"Summary2","target":{"type":"component","id":"rutenett"},
                 "overrides":[{"componentId":"rutenett","hideEmptyRows":{{(hideEmptyRows ? "true" : "false")}} }]}
                """
            )
            .Print(Data);

        AssertPrinted(expected, pdf);
    }

    [Theory]
    [InlineData("list", "Flere: Oslo + Bergen")]
    [InlineData("string", "Flere: Oslo, Bergen")]
    public async Task SummaryOfCheckboxes_FollowsItsDisplayType(string displayType, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithOptions("byer", ("1", "Oslo"), ("2", "Bergen"))
            .WithPage(
                "Side1",
                """{"id":"flere","type":"Checkboxes","textResourceBindings":{"title":"Flere"},"dataModelBindings":{"simpleBinding":"navn"},"optionsId":"byer"}"""
            )
            .WithPdfLayout(
                $$"""
                {"id":"s","type":"Summary2","target":{"type":"component","id":"flere"},
                 "overrides":[{"componentId":"flere","displayType":"{{displayType}}"}]}
                """
            )
            .Print(new Skjema { Navn = "1,2" });

        AssertPrinted(expected, pdf);
    }

    [Theory]
    [InlineData(74, "", "Flere: {0}, {1}")]
    [InlineData(75, "", "Flere: {0} + {1}")]
    [InlineData(75, "\"isCompact\":true,", "[] CompactSummary\n  Flere = {0}, {1}")]
    [InlineData(75, null, "Flere: {0}, {1}")]
    public async Task LongChoices_AreAListInASummaryThatIsNotCompact(int length, string? summary, string expected)
    {
        string first = new('x', 30);
        string second = new('y', length - first.Length - ", ".Length);
        string pdf = await new PrintTestApp()
            .WithOptions("lange", ("1", first), ("2", second))
            .WithPage("Side1", summary is null ? NameInput : LongChoices)
            .WithPdfLayout(
                summary is null
                    ? LongChoices
                    : $$"""{"id":"s","type":"Summary2",{{summary}}"target":{"type":"component","id":"flere"} }"""
            )
            .Print(new Skjema { Navn = "1,2" });

        AssertPrinted(string.Format(CultureInfo.InvariantCulture, expected, first, second), pdf);
    }

    [Fact]
    public async Task LongChoicesInATable_AreOnOneLine()
    {
        string label = new('x', 80);
        string pdf = await new PrintTestApp()
            .WithOptions("lange", ("1", label), ("2", label))
            .WithPage(
                "Side1",
                $$"""{"id":"rutenett","type":"Grid","rows":[{"cells":[{"component":"flere"}]}]},{{LongChoices}}"""
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"rutenett"}}""")
            .Print(new Skjema { Navn = "1,2" });

        AssertPrinted($"[] table\n  | {label}, {label}", pdf);
    }

    [Fact]
    public async Task Groups_AreFramedByTheLayout_AndInSummariesWhenNested()
    {
        const string groups = """
            {"id":"ytre","type":"Group","textResourceBindings":{"title":"Ytre"},"groupingIndicator":"panel","children":["indre"]},
            {"id":"indre","type":"Group","textResourceBindings":{"title":"Indre"},"children":[]}
            """;
        PrintTestApp App() => new PrintTestApp().WithPage("Side1", groups);

        AssertPrinted(
            "[Ytre] Panel\n  [Indre]",
            await App().WithPdfLayout(groups.Replace("ytre", "ytre2").Replace("indre", "indre2")).Print(Data)
        );
        AssertPrinted(
            "[Ytre]\n  [Indre] Outlined",
            await App()
                .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"ytre"}}""")
                .Print(Data)
        );
    }

    [Theory]
    [InlineData("Cards", "cards", "Navn: Kari")]
    [InlineData("Tabs", "tabs", "[Del]\n  Navn: Kari")]
    public async Task SummaryOfParts_NamesTabsButNotCards(string type, string parts, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""{"id":"deler","type":"{{type}}","{{parts}}":[{"id":"del","title":"Del","children":["navn"]}]},{{NameInput}}"""
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"deler"}}""")
            .Print(Data);

        AssertPrinted(expected, pdf);
    }

    [Theory]
    [InlineData("g", " ", "Navn: Kari")]
    [InlineData("g", "nøkkel-til-tom-tekst", "Navn: Kari")]
    [InlineData("g", "", "Navn: Kari")]
    [InlineData("alene", " ", ": Kari")]
    [InlineData("alene", "", "Alene: Kari")]
    public async Task BlankSummaryTitle_HidesTheTitle_ButAnEmptyOneOnlyThatOfAGroup(
        string id,
        string summaryTitle,
        string expected
    )
    {
        string pdf = await new PrintTestApp()
            .WithText("nøkkel-til-tom-tekst", "")
            .WithPage(
                "Side1",
                $$"""
                {"id":"g","type":"Group","textResourceBindings":{"title":"Gruppe","summaryTitle":"{{summaryTitle}}"},"children":["navn"]},
                {"id":"alene","type":"Input","textResourceBindings":{"title":"Alene","summaryTitle":"{{summaryTitle}}"},"dataModelBindings":{"simpleBinding":"navn"} },
                {{NameInput}}
                """
            )
            .WithPdfLayout($$"""{"id":"s","type":"Summary2","target":{"type":"component","id":"{{id}}"} }""")
            .Print(Data);

        AssertPrinted(expected, pdf);
    }

    [Fact]
    public async Task OptionLabels_AreTexts_AndAnswersAreNot()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"valg","type":"Dropdown","dataModelBindings":{"simpleBinding":"ja"},"options":[{"value":true,"label":"**Ja**"},{"value":false,"label":"Nei"}]},
                {"id":"navn2","type":"Input","dataModelBindings":{"simpleBinding":"navn"}}
                """
            )
            .Build(new Skjema { Ja = true, Navn = "**Kari**" });

        Assert.Equal(
            [new Label("**Ja**"), new Value("**Kari**")],
            document.Blocks.Cast<Field>().Select(field => field.Answer)
        );
    }

    [Theory]
    [InlineData("navn.tittel", "Fullt navn")]
    [InlineData("navn.kort", "Fullt navn")]
    [InlineData("fra.data", "Fullt navn")]
    [InlineData("ring.a", "ring.a")]
    public async Task TextThatIsTheKeyOfAnotherText_IsThatText(string title, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithText("navn.kort", "navn.tittel")
            .WithText("navn.tittel", "navn.felles")
            .WithText("navn.felles", "Fullt navn")
            .WithText("fra.data", "{0}", variable: "navn")
            .WithText("ring.a", "ring.b")
            .WithText("ring.b", "ring.a")
            .WithPdfLayout($$$"""{"id":"p","type":"Paragraph","textResourceBindings":{"title":"{{{title}}}"} }""")
            .Print(new Skjema { Navn = "navn.felles" });

        AssertPrinted(expected, pdf);
    }

    [Fact]
    public async Task QuestionsInALikert_CanBeKeysOfTexts()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithText("spørsmål", "{0}", variable: "personer[{0}].navn")
            .WithText("trivsel", "Trives du?")
            .WithPdfLayout(
                """
                {"id":"likert","type":"Likert","textResourceBindings":{"questions":"spørsmål"},
                 "dataModelBindings":{"questions":"personer","answer":"personer.alder"},"options":[{"value":1,"label":"Ja"}]}
                """
            )
            .Print(new Skjema { Personer = [new Person { Navn = "trivsel", Alder = 1 }] });

        AssertPrinted("Trives du?: Ja", pdf);
    }

    [Fact]
    public async Task ColumnsOfARepeatingGroup_AreAsWideAsInTheFrontend()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                People.Replace(
                    """
                    "maxCount":9
                    """,
                    """
                    "maxCount":9,"tableColumns":{"person-navn":{"width":"40%"},"person-alder":{"width":"65px"}}
                    """
                )
            )
            .Build(TwoPeople);

        Assert.Equal([0.4163, 0.1815], GetWidths(document));
    }

    [Fact]
    public async Task ColumnOfAGrid_IsAsWideAsItsHeaderOrWidestCellAsks()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"rutenett","type":"Grid","rows":[
                    {"header":true,"cells":[{"text":"To","width":"90%","cellStyle":{"colSpan":2}},{"text":"c","columnOptions":{"width":"30%"}},{"text":"d","columnOptions":{"width":"auto"}}]},
                    {"cells":[{"text":"a","columnOptions":{"width":"80%"}},{"text":"b","width":"10%"},{"text":"c","width":"20%"},null]},
                    {"cells":[{"text":"a"},{"text":"b","width":"20%"},{"text":"c"},{"text":"d"}]}]}
                """
            )
            .Build(Data);

        Assert.Equal([null, 0.1674, 0.2511, null], GetWidths(document));
    }

    [Fact]
    public async Task OuterColumnsOfAGrid_GetWhatTheFrontendTakesFromAllOfThem()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"rutenett","type":"Grid","rows":[{"header":true,"cells":[
                    {"text":"a","columnOptions":{"width":"20%"}},{"text":"b","columnOptions":{"width":"20%"}},
                    {"text":"c","columnOptions":{"width":"30%"}},{"text":"d","columnOptions":{"width":"30%"}}]}]}
                """
            )
            .Build(Data);

        Assert.Equal([0.2489, 0.1674, 0.2511, 0.3326], GetWidths(document));
    }

    private static IEnumerable<double?> GetWidths(PdfDocument document) =>
        Assert
            .IsType<Table>(Assert.Single(document.Blocks))
            .Widths!.Select(width => width is { } share ? Math.Round(share, 4) : (double?)null);

    [Theory]
    [InlineData("""{"alignText":"right"}""", "", "end")]
    [InlineData("""{"alignText":"center"}""", "", "center")]
    [InlineData("""{"width":"10%"}""", ""","formatting":{"number":{}}""", "end")]
    [InlineData("""{"width":"10%"}""", ""","formatting":{"number":{},"align":"center"}""", "center")]
    [InlineData("""{"alignText":"left"}""", ""","formatting":{"number":{}}""", "start")]
    [InlineData("null", ""","formatting":{"number":{}}""", "start")]
    public async Task ColumnOfARepeatingGroup_IsAlignedByItsSettingsOrNumberFormat(
        string column,
        string formatting,
        string expected
    )
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                People
                    .Replace(
                        "\"maxCount\":9",
                        $$"""
                        "maxCount":9,"tableColumns":{"person-alder":{{column}} }
                        """
                    )
                    .Replace("\"personer.alder\"}", "\"personer.alder\"}" + formatting)
            )
            .Build(TwoPeople);

        Assert.Equal([$"start {expected}", $"start {expected}", $"start {expected}"], GetAlignments(document));
    }

    [Fact]
    public async Task ColumnOfAGrid_IsAlignedByItsHeader_AndACellByItself()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"rutenett","type":"Grid","rows":[
                    {"header":true,"cells":[{"text":"To","cellStyle":{"colSpan":2}},{"text":"Sum","columnOptions":{"alignText":"right"}},{"text":"Alene","alignText":"center"}]},
                    {"cells":[{"text":"a","columnOptions":{"alignText":"right"}},{"text":"b"},{"component":"svar"},{"text":"d"}]},
                    {"cells":[{"text":"a"},{"text":"b"},{"text":"c","alignText":"left"},null]},
                    {"cells":[{"labelFrom":"svar","alignText":"center"},{"text":"b"},{"labelFrom":"svar"},null]}]},
                {"id":"svar","type":"Text","value":"1"}
                """
            )
            .Build(Data);

        Assert.Equal(
            ["start end center", "start start end start", "start start start start", "start start start start"],
            GetAlignments(document)
        );
    }

    [Fact]
    public async Task DateFromTheDataModel_IsPrintedInTheDefaultFormat()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """{"id":"dato","type":"Datepicker","textResourceBindings":{"title":"Dato"},"dataModelBindings":{"simpleBinding":"dato"}}"""
            )
            .Print(new Skjema { Dato = new DateTime(2026, 12, 24) });

        AssertPrinted("Dato: 24.12.2026", pdf);
    }

    private static IEnumerable<string> GetAlignments(PdfDocument document) =>
        document
            .Blocks.OfType<Table>()
            .Single()
            .Rows.Select(row => string.Join(' ', row.Cells.Select(cell => $"{cell.Align}".ToLowerInvariant())));

    [Fact]
    public async Task PageWithAListOfEverything_IsHiddenWhenItsFieldsAreEmpty_SinceTheUserWasNotAskedAboutTheList()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""{"id":"liste","type":"List","dataListId":"byer","tableHeaders":{"navn":"Navn"} },{{EmptyInput}}"""
            )
            .WithPdfLayout("""{"id":"s","type":"Summary2","hideEmptyFields":true}""");
        app.Mock<IDataListsService>()
            .Setup(lists => lists.GetDataList("byer", "nb", It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new DataList { ListItems = [new { Navn = "Oslo" }] });

        AssertPrinted("", await app.Print(Data));
    }

    [Fact]
    public async Task PartOfAnAddress_HasTheAppsLabel_AndTheFirstOneTheTitle()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """
                {"id":"a","type":"Address","textResourceBindings":{"title":"Bosted","zipCodeTitle":"Nummer"},
                 "dataModelBindings":{"address":"navn","zipCode":"navn","postPlace":"navn"} }
                """
            )
            .Print(Data);

        AssertPrinted("Bosted: Kari\nNummer: Kari (2/12)\nPoststed: Kari (5/12)", pdf);
    }
}
