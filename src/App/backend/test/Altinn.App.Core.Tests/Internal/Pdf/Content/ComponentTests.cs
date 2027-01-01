using Altinn.App.Core.Internal.Pdf.Content;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>How the components that show more than an answer are printed.</summary>
public class ComponentTests
{
    private const string FishInput = """
        {"id":"fisk","type":"Input","textResourceBindings":{"title":"Fisk"},"dataModelBindings":{"simpleBinding":"fisk"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari" };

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
}
