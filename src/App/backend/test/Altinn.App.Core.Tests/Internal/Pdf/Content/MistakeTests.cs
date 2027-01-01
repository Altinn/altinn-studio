using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>
/// Mistakes in an app's layouts and code. One in an expression or a list of options does not stop the PDF or hide an answer,
/// since the app itself works with it. One that keeps a component out of the PDF stops it.
/// </summary>
public class MistakeTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static Skjema Data => new() { Navn = "Kari", Personer = [new Person { Navn = "Ola" }] };

    [Theory]
    [InlineData("\"type\":\"Header\"", "There is no such type.")]
    public async Task ComponentThatTheAppHasToCorrect_StopsThePdfForGood_AndIsNamed(string component, string reason)
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"feil",{{component}} }""");

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Print(Data));

        Assert.StartsWith("Component 'feil' of type ", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith(" cannot be printed. " + reason, failure.Message, StringComparison.Ordinal);
        Assert.True(failure.IsPermanent);
    }

    [Fact]
    public async Task SettingThatCannotBeRead_StopsTheAutomaticPdf_AndItsComponentIsNamed()
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", """{"id":"feil","type":"Paragraph","grid":true}""");

        var failure = await Assert.ThrowsAsync<ApplicationConfigException>(() => app.Print(Data));

        Assert.Contains("'feil'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("$.grid", failure.Message, StringComparison.Ordinal);
    }
}
