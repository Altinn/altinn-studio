using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>A PDF never shows a file as another type than it is.</summary>
public class FileNameTests
{
    private const string Name = "vedtak\u202Efdp.exe";

    private const string Upload = """{"id":"filer","type":"FileUpload"}""";
    private const string Image = """{"id":"filer","type":"ImageUpload"}""";
    private const string Transfer = """
        {"id":"fil","type":"BrokerFileTransfer","dataModelBindings":{"fileTransferId":"tom","fileTransferStatus":"tom","fileName":"navn"} }
        """;

    private static string DisplayValueOf(string id) =>
        $$"""{"id":"svar","type":"Text","value":["displayValue","{{id}}"]}""";

    [Theory]
    [InlineData(Upload, """{"id":"s","type":"Summary2","target":{"type":"component","id":"filer"} }""")]
    [InlineData(Upload, """{"id":"s","type":"Summary","componentRef":"filer"}""")]
    [InlineData(Upload, "displayValue")]
    [InlineData(Upload, """{"id":"v","type":"AttachmentList"}""")]
    [InlineData(Upload, """{"id":"d","type":"SigningDocumentList"}""")]
    [InlineData(Image, """{"id":"s","type":"Summary2","target":{"type":"component","id":"filer"} }""")]
    [InlineData(Image, """{"id":"s","type":"Summary","componentRef":"gruppe"}""")]
    [InlineData(Transfer, """{"id":"s","type":"Summary2","target":{"type":"component","id":"fil"} }""")]
    [InlineData(Transfer, "displayValue")]
    public async Task NameThatTurnsItsEnding_IsShownWithTheEndingItHas(string component, string pdfLayout)
    {
        string id = component == Transfer ? "fil" : "filer";
        string pdf = await new PrintTestApp()
            .WithTask(
                PrintTestApp.TaskId,
                new AltinnTaskExtension
                {
                    TaskType = "signing",
                    SignatureConfiguration = new AltinnSignatureConfiguration { DataTypesToSign = ["filer"] },
                }
            )
            .WithPage("Side1", $$"""{"id":"gruppe","type":"Group","children":["{{id}}"]},{{component}}""")
            .WithPdfLayout(pdfLayout == "displayValue" ? DisplayValueOf(id) : pdfLayout)
            .WithUpload("filer", Name)
            .Print(new Skjema { Navn = Name, Tom = "Published" });

        Assert.Contains("vedtakfdp.exe", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Answer_KeepsTheCharactersThatTurnText()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"navn","type":"Input","dataModelBindings":{"simpleBinding":"navn"} }""")
            .Print(new Skjema { Navn = Name });

        Assert.Contains(Name, pdf, StringComparison.Ordinal);
    }
}
