using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>Summaries of components in a repeating group that are not in its rows themselves.</summary>
public class SummaryFromOutsideTests
{
    private const string Empty = "(Du har ikke lagt inn informasjon her)";

    private const string Fields = """
        {"id":"tekst","type":"Paragraph","textResourceBindings":{"title":"Om radene"}},
        {"id":"boks","type":"Group","textResourceBindings":{"title":"Boks"},"children":["i-boks","skjult"]},
        {"id":"i-boks","type":"Input","textResourceBindings":{"title":"I boks"},"dataModelBindings":{"simpleBinding":"personer.navn"}},
        {"id":"skjult","type":"Input","hidden":true,"textResourceBindings":{"title":"Skjult"},"dataModelBindings":{"simpleBinding":"personer.navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Nei", Personer = [new Person { Navn = "Kari" }] };

    private static string Group(string settings = "") =>
        $$"""
            {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["tekst","boks"]{{settings}} },{{Fields}}
            """;

    private static string SummaryOf(string id) =>
        $$"""{"id":"s","type":"Summary2","target":{"type":"component","id":"{{id}}"} }""";

    [Theory]
    [InlineData("""{"id":"s","type":"Summary","componentRef":"tekst"}""", "[] OldSummary\n  Om radene")]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"i-boks"}}""", $"I boks: {Empty}")]
    [InlineData(
        """{"id":"s","type":"Summary2","target":{"type":"component","id":"boks"}}""",
        $"[Boks]\n  I boks: {Empty}"
    )]
    [InlineData("""{"id":"s","type":"Summary2","target":{"type":"component","id":"skjult"}}""", "")]
    public async Task Component_IsPrintedAsEmpty_WhetherThereAreRowsOrNot(string summary, string expected)
    {
        PrintTestApp App() => new PrintTestApp().WithPage("Side1", Group()).WithPdfLayout(summary);

        AssertPrinted(expected, await App().Print(_data));
        AssertPrinted(expected, await App().Print(new Skjema()));
    }

    private const string Never = """["equals",["dataModel","navn"],"Nei"]""";

    [Theory]
    [InlineData($",\"hidden\":{Never}", "false")]
    [InlineData($",\"hiddenRow\":{Never}", "false")]
    [InlineData(""","tableColumns":{"boks":{"showInExpandedEdit":false}}""", "false")]
    [InlineData("", Never)]
    public async Task Component_IsHiddenWithItsGroupItsRowsOrItsPage(string settings, string hiddenPage)
    {
        PrintTestApp App() =>
            new PrintTestApp()
                .WithPage("Side1", Group(settings), hidden: hiddenPage)
                .WithPdfLayout(SummaryOf("i-boks"));

        AssertPrinted("", await App().Print(_data));
        AssertPrinted("", await App().Print(new Skjema { Navn = "Nei" }));
    }

    [Theory]
    [InlineData("personer")]
    [InlineData("boks")]
    public async Task Component_IsLeftOutWithWhatItIsIn(string excluded)
    {
        PrintTestApp App() =>
            new PrintTestApp()
                .WithPage("Side1", Group())
                .WithSettings(settings => settings.Components!.ExcludeFromPdf = [excluded])
                .WithPdfLayout(SummaryOf("i-boks"));

        AssertPrinted("", await App().Print(_data));
        AssertPrinted("", await App().Print(new Skjema()));
    }

    /// <summary>The PDF layout's own group has the same rows as the outer one in the form.</summary>
    [Theory]
    [InlineData("Ola", $"Medlem i Ola: {Empty}")]
    [InlineData("Kari", "")]
    public async Task ComponentInAnInnerRow_IsSeenFromTheOuterRow(string leader, string expected)
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                """
                {"id":"grupper","type":"RepeatingGroup","dataModelBindings":{"group":"grupper"},"children":["medlemmer"],
                 "hiddenRow":["equals",["dataModel","grupper.leder"],"Kari"]},
                {"id":"medlemmer","type":"RepeatingGroup","dataModelBindings":{"group":"grupper.medlemmer"},"children":["medlem"]},
                {"id":"medlem","type":"Input","textResourceBindings":{"title":["concat","Medlem i ",["dataModel","grupper.leder"]]},
                 "dataModelBindings":{"simpleBinding":"grupper.medlemmer.navn"}}
                """
            )
            .WithPdfLayout(
                $$"""
                {"id":"i-pdf","type":"RepeatingGroup","dataModelBindings":{"group":"grupper"},"children":["s"],"edit":{"mode":"showAll"} },
                {{SummaryOf("medlem")}}
                """
            )
            .Print(new Skjema { Grupper = [new Gruppe { Leder = leader, Medlemmer = [new Person { Navn = "Per" }] }] });

        AssertPrinted($"[] rows{(expected.Length > 0 ? $"\n  {expected}" : "")}", pdf);
    }

    [Fact]
    public async Task ComponentInATaskWithoutFormData_StopsThePdfOnlyWhenItDoesNotExist()
    {
        PrintTestApp App(string id) =>
            new PrintTestApp()
                .WithPage(
                    "Side1",
                    """{"id":"fisk","type":"Input","dataModelBindings":{"simpleBinding":"fisk"}}""",
                    SubformFolder
                )
                .WithPage("Side1", Group())
                .WithPdfLayout(
                    $$"""{"id":"s","type":"Summary2","target":{"type":"component","id":"{{id}}","taskId":"{{SubformFolder}}"} }"""
                );

        AssertPrinted("", await App("fisk").Print(_data));
        await Assert.ThrowsAsync<PdfGenerationException>(() => App("finnes-ikke").Print(_data));
    }
}
