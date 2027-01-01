using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>How the components that show more than an answer are printed.</summary>
public class ComponentTests
{
    private const string Subform = """
        {"id":"fangst","type":"Subform","layoutSet":"Fangst","textResourceBindings":{"title":"Fangst"},
         "entryDisplayName":["concat","Nr. ",["dataModel","fisk"]],
         "tableColumns":[{"headerContent":"Art","cellContent":{"query":"fisk","default":"Ukjent"}},
                         {"headerContent":"Stor","cellContent":{"value":["upperCase",["dataModel","fisk"]]}}]}
        """;

    private const string FishInput = """
        {"id":"fisk","type":"Input","textResourceBindings":{"title":"Fisk"},"dataModelBindings":{"simpleBinding":"fisk"}}
        """;

    private const string List = """
        {"id":"liste","type":"List","dataListId":"byer","textResourceBindings":{"title":"Byer"},"tableHeaders":{"navn":"Navn","alder":"Alder"}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari" };

    private static PrintTestApp WithCatch(params Underskjema[] entries) =>
        new PrintTestApp().WithPage("Side1", FishInput, PrintTestApp.SubformFolder).WithEntries(entries);

    [Fact]
    public async Task SubformInASummary_PrintsEachEntryOnAPageOfItsOwn()
    {
        string pdf = await WithCatch(new Underskjema { Fisk = "Torsk" }, new Underskjema { Fisk = "Sei" })
            .WithPage("Side1", Subform)
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"layoutSet"}}""")
            .Print(_data);

        AssertPrinted(
            """
            [] <- new page
              Fangst
              [Nr\. Torsk]
                Fisk: Torsk
            [] <- new page
              Fangst
              [Nr\. Sei]
                Fisk: Sei
            """,
            pdf
        );
    }

    [Fact]
    public async Task ExpressionsInASubform_SeeTheComponentsOfTheirOwnEntry()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {{FishInput}},
                {"id":"t","type":"Paragraph","textResourceBindings":{"title":"Kvote"},
                 "hidden":["notEquals",["component","fisk"],"Torsk"]}
                """,
                PrintTestApp.SubformFolder
            )
            .WithEntries(new Underskjema { Fisk = "Torsk" }, new Underskjema { Fisk = "Sei" })
            .WithPage("Side1", """{"id":"fangst","type":"Subform","layoutSet":"Fangst"}""")
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"layoutSet"}}""")
            .Print(_data);

        AssertPrinted("[] <- new page\n  Fisk: Torsk\n  Kvote\n[] <- new page\n  Fisk: Sei", pdf);
    }

    [Theory]
    [InlineData(PrintTestApp.SubformFolder)]
    [InlineData(PrintTestApp.OtherSubformFolder)]
    public async Task EntryThatIsPrintedTwice_HidesTheSameBothTimes(string secondFolder)
    {
        string components = $$"""
            {{FishInput}},
            {"id":"t","type":"Paragraph","textResourceBindings":{"title":"Kvote"},
             "hidden":["notEquals",["component","fisk"],"Torsk"]}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", components, PrintTestApp.SubformFolder)
            .WithPage("Side1", components, PrintTestApp.OtherSubformFolder)
            .WithEntries(new Underskjema { Fisk = "Sei" }, new Underskjema { Fisk = "Torsk" })
            .WithPage(
                "Side1",
                $$"""
                {"id":"tabell","type":"Subform","layoutSet":"Fangst","tableColumns":[{"headerContent":"Fisk","cellContent":{"value":["component","fisk"]} } ]},
                {"id":"andre","type":"Subform","layoutSet":"{{secondFolder}}"},
                {"id":"etterpaa","type":"Paragraph","textResourceBindings":{"title":["component","navn"]} },
                {{FishInput.Replace("fisk", "navn", StringComparison.Ordinal)}}
                """
            )
            .WithPdfLayout(
                """
                {"id":"tabell-s","type":"Summary2","target":{"type":"component","id":"tabell"},"overrides":[{"componentId":"tabell","display":"table"}]},
                {"id":"andre-s","type":"Summary2","target":{"type":"component","id":"andre"}},
                {"id":"etterpaa-s","type":"Summary2","target":{"type":"component","id":"etterpaa"}}
                """
            )
            .Print(new Skjema { Navn = "Kari" });

        AssertPrinted(
            """
            [] table
              = Fisk
              | Sei
              | Torsk
            [] <- new page
              Fisk: Sei
            [] <- new page
              Fisk: Torsk
              Kvote
            Kari
            """,
            pdf
        );
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 2)]
    public async Task SubformEntries_AreReadOnlyWhenTheyArePrinted(bool isHidden, int expectedReads)
    {
        // The rows of a repeating group come from the data
        PrintTestApp app = new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"g","type":"RepeatingGroup","dataModelBindings":{"group":"fiskere"},"children":["n"]},
                {"id":"n","type":"Input","dataModelBindings":{"simpleBinding":"fiskere.navn"}}
                """,
                PrintTestApp.SubformFolder
            )
            .WithEntries(new Underskjema(), new Underskjema())
            .WithPage("Side1", """{"id":"fangst","type":"Subform","layoutSet":"Fangst"}""")
            .WithPdfLayout(
                $$"""
                {"id":"s","type":"Summary2","target":{"type":"layoutSet"},
                 "overrides":[{"componentId":"fangst","hidden":{{(isHidden ? "true" : "false")}}}]}
                """
            );

        await app.Print(_data);

        Assert.Equal(expectedReads, app.EntryReads);
    }

    [Theory]
    [InlineData(
        """{"id":"s","type":"Summary2","target":{"type":"component","id":"fangst"},"overrides":[{"componentId":"fangst","display":"table"}]}"""
    )]
    [InlineData(Subform)]
    public async Task SubformAsATable_HasTheColumnsOfTheLayout(string pdfLayout)
    {
        PrintTestApp app = WithCatch(new Underskjema { Fisk = "Torsk" }, new Underskjema());
        string pdf = await app.WithPage("Side1", pdfLayout == Subform ? FishInput : Subform)
            .WithPdfLayout(pdfLayout)
            .Print(_data);

        AssertPrinted(
            """
            [Fangst] table
              = Art | Stor
              | Torsk | TORSK
              | Ukjent | 
            """,
            pdf
        );
    }

    [Fact]
    public async Task SubformWithoutEntries_HasNoAnswer()
    {
        string pdf = await WithCatch().WithPage("Side1", FishInput).WithPdfLayout(Subform).Print(_data);

        AssertPrinted("Fangst: (Du har ikke lagt inn informasjon her)", pdf);
    }

    [Fact]
    public async Task AutomaticPdf_HasTheSubformsAfterEverythingElse()
    {
        string pdf = await WithCatch(new Underskjema { Fisk = "Torsk" })
            .WithPage("Side1", Subform)
            .WithPage("Side2", """{"id":"tekst","type":"Paragraph","textResourceBindings":{"title":"Til slutt"}}""")
            .Print(_data);

        AssertPrinted(
            """
            Facts
            Til slutt
            [] <- new page
              Fangst
              [Nr\. Torsk]
                Fisk: Torsk
            """,
            pdf
        );
    }

    [Theory]
    [InlineData(null, "Facts\nFisk: Sei\n")]
    [InlineData("Pdf", "Bare Sei\n")]
    public async Task SubformEntryWithAPdfOfItsOwn_PrintsThatEntry(string? pdfLayout, string expected)
    {
        string pdf = await WithCatch(new Underskjema { Fisk = "Torsk" }, new Underskjema { Fisk = "Sei" })
            .WithPage(
                "Pdf",
                """{"id":"p","type":"Paragraph","textResourceBindings":{"title":["concat","Bare ",["component","fisk"]]}}""",
                PrintTestApp.SubformFolder
            )
            .WithPage("Side1", Subform)
            .WithSettings(
                settings =>
                {
                    settings.Pages!.PdfLayoutName = pdfLayout;
                    settings.Pages.Order = ["Side1"];
                },
                PrintTestApp.SubformFolder
            )
            .Print(_data, subformEntry: 1);

        Assert.Equal(expected, pdf.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task ListWithSeveralChoices_PrintsTheChosenRows()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                List
                    + ""","dataModelBindings":{"group":"personer","navn":"personer.navn","alder":"personer.alder","checked":"personer.valgt"}}"""
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .Print(
                new Skjema
                {
                    Personer =
                    [
                        new Person
                        {
                            Navn = "Kari",
                            Alder = 40,
                            Valgt = true,
                        },
                        new Person
                        {
                            Navn = "Ola",
                            Alder = 50,
                            Valgt = false,
                        },
                    ],
                }
            );

        AssertPrinted(
            """
            [Byer] table
              = Navn | Alder
              | Kari | 40
            """,
            pdf
        );
    }

    [Fact]
    public async Task ListWithoutChoices_PrintsTheListItself()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPdfLayout(List + ""","pagination":{"default":2,"alternatives":[2]}}""")
            .WithPage("Side1", FishInput.Replace("fisk", "navn"));
        app.Mock<IDataListsService>()
            .Setup(lists =>
                lists.GetDataList("byer", "nb", It.Is<Dictionary<string, string>>(query => query["size"] == "2"))
            )
            .ReturnsAsync(new DataList { ListItems = [new { Navn = "Oslo", Alder = 978 }] });

        string pdf = await app.Print(_data);

        AssertPrinted(
            """
            [Byer] table
              = Navn | Alder
              | Oslo | 978
            """,
            pdf
        );
    }

    [Fact]
    public async Task ColumnsOfAList_AreAsWideAsTheLayoutSays()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPdfLayout(List + ""","tableColumns":{"navn":{"width":"30%"}}}""")
            .WithPage("Side1", FishInput.Replace("fisk", "navn"));
        app.Mock<IDataListsService>()
            .Setup(lists => lists.GetDataList("byer", "nb", It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new DataList { ListItems = [new { Navn = "Oslo", Alder = 978 }] });

        PdfDocument document = await app.Build(_data);

        Assert.Equal([0.3, null], Assert.IsType<Table>(Assert.Single(document.Blocks)).Widths);
    }

    [Fact]
    public async Task Uploads_AreATable_WithWhatTheUserSaysEachFileIs()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """
                {"id":"bilder","type":"FileUpload","textResourceBindings":{"title":"Bilder"}},
                {"id":"vedlegg","type":"FileUpload","textResourceBindings":{"title":"Vedlegg","tagTitle":"Type"},"optionsId":"typer"},
                {"id":"tomme","type":"FileUpload","textResourceBindings":{"title":"Tomme"}}
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithOptions("typer", ("k", "Kart"))
            .WithUpload("bilder", "hus.png")
            .WithUpload("vedlegg", "a.pdf", "k")
            .WithUpload("vedlegg", "b.pdf")
            .WithUpload("vedlegg", "c.pdf", "x")
            .Print(_data);

        AssertPrinted(
            """
            [Bilder] table
              = Navn | Filstørrelse
              | hus.png | 2,00 KB
            [Vedlegg] table
              = Navn | Filstørrelse | Type
              | a.pdf | 2,00 KB | Kart
              | b.pdf | 2,00 KB | 
              | c.pdf | 2,00 KB | x
            Tomme: (Du har ikke lagt inn informasjon her)
            """,
            pdf
        );
    }

    [Theory]
    [InlineData("""{"title":"Bilder","description":"Last opp"}""", "Last opp")]
    [InlineData("""{"description":"Last opp"}""", null)]
    public async Task HelpTextOfAnUpload_BelongsToItsTitle(string texts, string? expected)
    {
        PrintTestApp App() =>
            new PrintTestApp()
                .WithPdfLayout($$"""{"id":"bilder","type":"FileUpload","textResourceBindings":{{texts}} }""")
                .WithPage("Side1", FishInput.Replace("fisk", "navn"));

        PdfDocument empty = await App().Build(_data);
        PdfDocument filled = await App().WithUpload("bilder", "hus.png").Build(_data);

        Assert.Equal(expected, Assert.IsType<Field>(Assert.Single(empty.Blocks)).Description);
        Assert.Equal(expected, Assert.IsType<Table>(Assert.Single(filled.Blocks)).Description);
    }

    [Fact]
    public async Task Lookups_HaveAFieldForEachPart_AndHideTheLastDigitsOfAPersonNumber()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """
                {"id":"p","type":"PersonLookup","textResourceBindings":{"title":"Søker"},"dataModelBindings":{"ssn":"navn","fullName":"tom"}},
                {"id":"o","type":"OrganizationLookup","textResourceBindings":{"title":"Firma"},"dataModelBindings":{"orgnr":"navn"}}
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .Print(new Skjema { Navn = "01039012345", Tom = "Sophie Salt" });

        AssertPrinted(
            """
            [Søker]
              Fødselsnummer: 010390 *****
              Navn: Sophie Salt
            [Firma]
              Organisasjonsnummer: 01039012345
            """,
            pdf
        );
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(""","fullName":"tom","firstName":"navn","lastName":"navn" """, "Salt")]
    [InlineData(""","firstName":"navn","middleName":"tom","lastName":"navn" """, "Kari Salt Kari")]
    [InlineData(""","fullName":"dato","firstName":"navn","middleName":"dato","lastName":"tom" """, "Kari Salt")]
    [InlineData(""","fullName":"dato" """, "(Du har ikke lagt inn informasjon her)")]
    public async Task NameOfAPerson_IsTheFullNameOrElseItsParts_AndLeftOutWhenTheAppDoesNotStoreIt(
        string bindings,
        string? expected
    )
    {
        string person = $$"""
            {"id":"p","type":"PersonLookup","textResourceBindings":{"title":"Søker"},"dataModelBindings":{"ssn":"navn"{{bindings}} } }
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithPdfLayout(person)
            .Print(new Skjema { Navn = "Kari", Tom = "Salt" });

        AssertPrinted("[Søker]\n  Fødselsnummer: Kari" + (expected is null ? "" : $"\n  Navn: {expected}"), pdf);
    }

    [Theory]
    [InlineData("wwwroot/fisk.svg")]
    [InlineData("/ttd/mocked-app/fisk.svg")]
    [InlineData("fisk.svg")]
    [InlineData("fisk.svg?v=2#a")]
    [InlineData("%66isk.svg")]
    [InlineData("https://eksempel.no/fisk.svg")]
    [InlineData("data:image/svg+xml;base64,PHN2Zy8+")]
    [InlineData("data:image/svg+xml,%3Csvg/%3E")]
    public async Task Image_ComesFromTheAppTheWebOrItsAddress(string address)
    {
        string pdf = await PrintImage(address);

        AssertPrinted("image <svg/> of En fisk", pdf);
    }

    [Fact]
    public async Task ImageInAnotherOfTheOwnersApps_IsOnTheSameHost()
    {
        string address = TestRuntimeConfiguration
            .GeneralSettings()
            .FormattedExternalAppBaseUrl(new AppIdentifier("ttd", "annen-app"));

        string pdf = await new PrintTestApp()
            .WithFile($"{address}fisk.svg", "<svg/>")
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithPdfLayout("""{"id":"b","type":"Image","image":{"src":{"nb":"/ttd/annen-app/fisk.svg"}} }""")
            .Print(_data);

        AssertPrinted("image <svg/> of ", pdf);
    }

    [Theory]
    [InlineData("50%", 0.5, null)]
    [InlineData("400%", 4.0, null)]
    [InlineData("200px", null, 200.0)]
    public async Task ImageWidth_IsAPartOfTheImagesOwnSizeOrAMaximum(string width, double? scale, double? maxWidth)
    {
        PdfDocument document = await new PrintTestApp()
            .WithPdfLayout(
                $$$"""{"id":"b","type":"Image","image":{"src":{"nb":"fisk.svg"},"width":"{{{width}}}","align":"flex-end"} }"""
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithFile("fisk.svg", "<svg/>")
            .Build(_data);

        var image = Assert.IsType<Image>(Assert.Single(document.Blocks));
        Assert.Equal((scale, maxWidth, Alignment.End), (image.Scale, image.MaxWidth, image.Align));
    }

    [Theory]
    [InlineData("Published", "Sendt (success)")]
    [InlineData("AllConfirmedDownloaded", "Sendt (success)")]
    [InlineData("Purged", "Sendt (success)")]
    [InlineData("UploadProcessing", "Kontrolleres (info)")]
    [InlineData("Failed", "Avvist (danger)")]
    [InlineData("UploadStarted", "Ikke ferdig sendt (warning)")]
    public async Task FileTransfer_IsPrintedWithItsStatusAndId(string status, string expected)
    {
        string pdf = await PrintFileTransfer("\"fileName\":\"navn\",", new Skjema { Navn = "7c1f", Tom = status });

        AssertPrinted($"Fil: 7c1f / {expected}, Formidlings-ID: 7c1f", pdf);
    }

    [Theory]
    [InlineData("Published", "Filen er sendt")]
    [InlineData("UploadProcessing", "Filen er sendt")]
    [InlineData("Failed", "Filen som sendes")]
    [InlineData("Initialized", "Filen som sendes")]
    public async Task FileTransferWithoutAFileName_SaysWhatTheFileIs(string status, string expected)
    {
        string pdf = await PrintFileTransfer("", new Skjema { Navn = "7c1f", Tom = status });

        Assert.StartsWith($"Fil: {expected} / ", pdf);
    }

    [Fact]
    public async Task FileTransferThatIsNotStarted_IsNoAnswer()
    {
        string pdf = await PrintFileTransfer("", new Skjema());

        AssertPrinted("Fil: (Du har ikke lagt inn informasjon her)", pdf);
    }

    [Fact]
    public async Task UploadedImage_IsPrintedInsteadOfItsName()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """
                {"id":"bilde","type":"ImageUpload","textResourceBindings":{"title":"Bilde"}},
                {"id":"tomt","type":"ImageUpload","textResourceBindings":{"title":"Tomt"}}
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithUpload("bilde", "hus.png")
            .Print(_data);

        AssertPrinted("Bilde: image hus.png of hus.png\nTomt: (Du har ikke lastet opp noe bilde)", pdf);
    }

    [Fact]
    public async Task MapWithALocation_IsPrintedWithItsTilesAndCoordinates()
    {
        string pdf = await PrintMap("""{"simpleBinding":"navn"}""", "59.9139,10.7522");

        AssertPrinted("Sted: Valgt lokasjon: 59.9139° nord, 10.7522° øst (6 tiles, © Kartet)", pdf);
    }

    [Fact]
    public async Task SoundVideoAndFrames_ArePrintedAsTheirTexts()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """
                {"id":"a","type":"Audio","textResourceBindings":{"altText":"Lyden av havet"}},
                {"id":"v","type":"Video"},
                {"id":"i","type":"IFrame","textResourceBindings":{"title":"<b>Innhold</b>"}}
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .Print(_data);

        AssertPrinted("Lyden av havet\n<html><b>Innhold</b>", pdf);
    }

    [Theory]
    [InlineData("s", """{"id":"s","type":"Summary2","target":{"type":"component","id":"g"}}""")]
    [InlineData("s", """{"id":"s","type":"Summary","componentRef":"g","largeGroup":true}""")]
    [InlineData("g", "")]
    public async Task AccordionGroup_HasNoTitleOrDescription_AsInTheForm(string printed, string summary)
    {
        const string group = """
            {"id":"g","type":"AccordionGroup","textResourceBindings":{"title":"Gruppe","description":"Om gruppen"},"children":["a"]},
            {"id":"a","type":"Accordion","textResourceBindings":{"title":"En"},"children":["t"]},
            {"id":"t","type":"Paragraph","textResourceBindings":{"title":"Tekst"}}
            """;
        bool isSummary = printed == "s";
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", isSummary ? group : "")
            .WithPdfLayout(isSummary ? summary : group)
            .Build(_data);

        var printedGroup = Assert.IsType<Group>(Assert.Single(document.Blocks));
        Group accordions =
            printedGroup.Kind is GroupKind.OldSummary
                ? Assert.IsType<Group>(Assert.Single(printedGroup.Blocks))
                : printedGroup;
        Assert.Equal((null, null), (accordions.Title, accordions.Description));
        Assert.Equal("En", Assert.IsType<Group>(Assert.Single(accordions.Blocks)).Title);
    }

    [Fact]
    public async Task AccordionGroupThatIsExcluded_TakesItsAccordionsWithIt()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"layoutSet"}}""")
            .WithPage(
                "Side1",
                """
                {"id":"g1","type":"AccordionGroup","children":["a1"]},
                {"id":"a1","type":"Accordion","textResourceBindings":{"title":"En"},"children":["t1"]},
                {"id":"t1","type":"Paragraph","textResourceBindings":{"title":"Tekst 1"}},
                {"id":"g2","type":"AccordionGroup","children":["a2"]},
                {"id":"a2","type":"Accordion","textResourceBindings":{"title":"To"},"children":["t2"]},
                {"id":"t2","type":"Paragraph","textResourceBindings":{"title":"Tekst 2"}}
                """
            )
            .WithSettings(settings => settings.Components!.ExcludeFromPdf = ["g1"])
            .Print(_data);

        AssertPrinted("[] Accordions\n  [To] Accordion\n    Tekst 2", pdf);
    }

    [Fact]
    public async Task AttachmentList_HasTheNamesOfItsFiles()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """{"id":"v","type":"AttachmentList","textResourceBindings":{"title":"Vedlegg"},"dataTypeIds":["bilder"]}"""
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithUpload("bilder", "hus.png")
            .WithUpload("annet", "a.pdf")
            .Print(_data);

        AssertPrinted("[Vedlegg]\n  hus.png", pdf);
    }

    public static TheoryData<string, DataType> TypesForTheAppOnly =>
        new()
        {
            {
                "app logic",
                new DataType { AppLogic = new ApplicationLogic() }
            },
            {
                "contributors",
                new DataType { AllowedContributors = ["app:owned"] }
            },
#pragma warning disable CS0618 // The old spelling is what is tested
            {
                "contributers",
                new DataType { AllowedContributers = ["app:owned"] }
            },
#pragma warning restore CS0618
        };

    [Theory]
    [MemberData(nameof(TypesForTheAppOnly))]
    public async Task AttachmentList_LeavesOutFilesThatTheAppKeepsToItself_AlsoWhenItNamesThem(
        string reason,
        DataType type
    )
    {
        type.Id = "intern";
        PrintTestApp app = new PrintTestApp()
            .WithPdfLayout(
                """
                {"id":"v1","type":"AttachmentList","textResourceBindings":{"title":"Alle"}},
                {"id":"v2","type":"AttachmentList","textResourceBindings":{"title":"Valgte"},"dataTypeIds":["intern","annet"]}
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"));
        app.Metadata.DataTypes.Add(type);
        app.WithUpload("intern", $"{reason}.json").WithUpload("annet", "a.pdf");

        AssertPrinted("[Alle]\n  a.pdf\n[Valgte]\n  a.pdf", await app.Print(_data));
    }

    [Fact]
    public async Task AttachmentList_LeavesOutFilesWithoutAName()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout("""{"id":"v","type":"AttachmentList"}""")
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithUpload("annet", "")
            .WithUpload("annet", "a.pdf")
            .Print(_data);

        AssertPrinted("a.pdf", pdf);
    }

    [Theory]
    [InlineData("true", "Bilde av huset – hus.png", "a.pdf")]
    [InlineData("false", "hus.png", "a.pdf")]
    public async Task AttachmentList_SaysWhatEachFileIsWhenAsked(string isAsked, string described, string undescribed)
    {
        PrintTestApp app = new PrintTestApp()
            .WithPdfLayout($$"""{"id":"v","type":"AttachmentList","showDataTypeDescriptions":{{isAsked}}}""")
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithText("bilde", "Bilde av huset")
            .WithUpload("bilder", "hus.png")
            .WithUpload("annet", "a.pdf");
        app.Metadata.DataTypes.Single(type => type.Id == "bilder").Description = new() { ["nb"] = "bilde" };

        AssertPrinted($"{undescribed}\n{described}", await app.Print(_data));
    }

    [Theory]
    [InlineData("true", "[Vedlegg]\n  a.pdf\n  [Tegninger]\n    plan 2.png\n    plan 10.png\n  [Bilder]\n    hus.png")]
    [InlineData("false", "[Vedlegg]\n  a.pdf\n  hus.png\n  plan 2.png\n  plan 10.png")]
    public async Task AttachmentList_GroupsTheFilesWhenAsked(string isAsked, string expected)
    {
        PrintTestApp app = new PrintTestApp()
            .WithPdfLayout(
                $$"""{"id":"v","type":"AttachmentList","textResourceBindings":{"title":"Vedlegg"},"groupByDataTypeGrouping":{{isAsked}}}"""
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithText("tegning", "Tegninger")
            .WithUpload("plan", "plan 10.png")
            .WithUpload("bilder", "hus.png")
            .WithUpload("snitt", "plan 2.png")
            .WithUpload("annet", "a.pdf");
        app.Metadata.DataTypes.Single(type => type.Id == "plan").Grouping = "tegning";
        app.Metadata.DataTypes.Single(type => type.Id == "snitt").Grouping = "Tegninger";
        app.Metadata.DataTypes.Single(type => type.Id == "bilder").Grouping = "Bilder";

        AssertPrinted(expected, await app.Print(_data));
    }

    [Theory]
    [InlineData("""{"id":"v","type":"AttachmentList"}""", "bilde 2.png\nbilde 10.png\nvedlegg.pdf")]
    [InlineData(
        """{"id":"filer","type":"FileUpload"}""",
        "[] table\n  = Navn | Filstørrelse\n  | bilde 2.png | 2,00 KB\n  | bilde 10.png | 2,00 KB\n  | vedlegg.pdf | 2,00 KB"
    )]
    public async Task Files_AreInTheOrderOfTheirNames(string pdfLayout, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(pdfLayout)
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithUpload("filer", "vedlegg.pdf")
            .WithUpload("filer", "bilde 10.png")
            .WithUpload("filer", "bilde 2.png")
            .Print(_data);

        AssertPrinted(expected, pdf);
    }

    [Fact]
    public async Task Link_HasItsTextAndAddress()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """{"id":"l","type":"Link","textResourceBindings":{"title":"Les mer","target":"https://altinn.no"}}"""
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .Print(_data);

        AssertPrinted("Les mer -> https://altinn.no", pdf);
    }

    private static Task<string> PrintFileTransfer(string fileNameBinding, Skjema data) =>
        new PrintTestApp()
            .WithPdfLayout(
                $$$"""
                {"id":"fil","type":"BrokerFileTransfer","textResourceBindings":{"title":"Fil"},
                 "dataModelBindings":{{{{fileNameBinding}}}"fileTransferId":"navn","fileTransferStatus":"tom"} }
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .Print(data);

    [Theory]
    [InlineData("""{"suffix":" timer "}""", "", "12", "12_timer")]
    [InlineData("""{"prefix":"kr"}""", "", "12", "kr_12")]
    [InlineData("""{"prefix":" + "}""", "", "47", "+47")]
    [InlineData("""{"suffix":["if",["equals",["dataModel","tom"],"to"],"uker"]}""", "", "12", "12_uker")]
    [InlineData("""{"suffix":"kr"}""", """{"number":{"thousandSeparator":" "}}""", "1200", "1 200_kr")]
    [InlineData("""{"suffix":"kr"}""", """{"currency":"NOK"}""", "1200", "kr 1_200")]
    [InlineData("""{"suffix":"kr"}""", """{"unit":"kilogram","position":"suffix"}""", "12", "12 kg")]
    [InlineData("""{"suffix":"kr"}""", """{"number":{"suffix":" euro"}}""", "12", "12 euro")]
    [InlineData("""{"suffix":"kr"}""", "", null, "(Du har ikke lagt inn informasjon her)")]
    public async Task UnitBesideAField_IsPrintedWithTheAnswer_UnlessTheNumberFormatHasOne(
        string texts,
        string formatting,
        string? value,
        string expected
    )
    {
        string format = formatting.Length > 0 ? $",\"formatting\":{formatting}" : "";
        string input =
            $$"""{"id":"tall","type":"Input","textResourceBindings":{{texts}},"dataModelBindings":{"simpleBinding":"navn"}{{format}}}""";
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", input)
            .WithPdfLayout("""{"id":"s","type":"Summary2","target":{"type":"component","id":"tall"}}""");

        string pdf = await app.Print(new Skjema { Navn = value, Tom = "to" });

        AssertPrinted($": {expected.Replace('_', '\u00a0')}", pdf);
    }

    [Theory]
    [InlineData("0184", "Postnr: 0184 (2/12)")]
    [InlineData(null, "Postnr: (Du har ikke lagt inn informasjon her) (5/12)")]
    public async Task PostcodeOfAnAddress_HasRoomForTheTextThatSaysItIsEmpty(string? postcode, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """{"id":"a","type":"Address","dataModelBindings":{"address":"navn","zipCode":"tom","postPlace":"navn"}}"""
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .Print(new Skjema { Navn = "Oslo", Tom = postcode });

        Assert.Contains(expected, pdf, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnitBesideAField_IsNotInItsDisplayValue()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                """{"id":"tall","type":"Input","textResourceBindings":{"suffix":"timer"},"dataModelBindings":{"simpleBinding":"navn"}}"""
            )
            .WithPdfLayout("""{"id":"p","type":"Paragraph","textResourceBindings":{"title":["displayValue","tall"]}}""")
            .Print(new Skjema { Navn = "12" });

        AssertPrinted("12", pdf);
    }

    private static Task<string> PrintImage(string address) =>
        new PrintTestApp()
            .WithPdfLayout(
                $$$"""
                {"id":"b","type":"Image","textResourceBindings":{"altTextImg":"En fisk"},"image":{"src":{"nb":"{{{address}}}"},"width":"50%"} }
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithFile("fisk.svg", "<svg/>")
            .WithFile("https://eksempel.no/fisk.svg", "<svg/>")
            .Print(_data);

    private static Task<string> PrintMap(string bindings, string location) =>
        new PrintTestApp()
            .WithPdfLayout(
                $$"""
                {"id":"k","type":"Map","textResourceBindings":{"title":"Sted"},"dataModelBindings":{{bindings}},
                 "layers":[{"url":"https://kart.eksempel.no/{z}/{x}/{y}.png","attribution":"© Kartet"}] }
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .Print(new Skjema { Navn = location });

    [Theory]
    [InlineData("""{"id":"g","type":"Grid","rows":[{"cells":[{"component":"k"}]}]},""", "[] table\n  | Oslo, sentrum")]
    [InlineData("", ": Oslo,sentrum")]
    public async Task PlaceThatCannotBeRead_IsPrintedAsItIsStored(string grid, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithPdfLayout(grid + """{"id":"k","type":"Map","dataModelBindings":{"simpleBinding":"navn"} }""")
            .Print(new Skjema { Navn = "Oslo,sentrum" });

        AssertPrinted(expected, pdf);
    }

    [Fact]
    public async Task WhatAFileIs_IsLeftOutWhenTheAppFiltersOutTheOption()
    {
        string pdf = await new PrintTestApp()
            .WithPdfLayout(
                """
                {"id":"filer","type":"FileUpload","options":[{"value":"k","label":"Kart"}],"optionFilter":["notEquals",["value"],"k"]}
                """
            )
            .WithPage("Side1", FishInput.Replace("fisk", "navn"))
            .WithUpload("filer", "a.pdf", "k")
            .Print(_data);

        AssertPrinted("[] table\n  = Navn | Filstørrelse | \n  | a.pdf | 2,00 KB | ", pdf);
    }
}
