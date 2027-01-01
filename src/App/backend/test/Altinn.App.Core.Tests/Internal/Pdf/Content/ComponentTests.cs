using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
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

    private static readonly Skjema _data = new() { Navn = "Kari" };

    private static PrintTestApp WithCatch(params Underskjema[] entries) =>
        new PrintTestApp().WithPage("Side1", FishInput, PrintTestApp.SubformFolder).WithEntries(entries);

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
