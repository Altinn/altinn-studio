using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Pdf.Content;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a PDF contains when the task has a PDF layout of its own.</summary>
public class PdfLayoutTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static Skjema Data => new() { Navn = "Kari" };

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
    public async Task CustomComponent_IsLeftOutAndReported()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout("""{"id":"egen","type":"Custom","textResourceBindings":{"title":"Egen"}}""");

        PdfDocument document = await app.Build(Data);

        Assert.Empty(document.Blocks);
        Assert.Equal("egen", Assert.Single(app.CustomComponents));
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
