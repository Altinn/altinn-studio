using Altinn.App.Core.Internal.Pdf.Content;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>A PDF never shows a file as another type than it is.</summary>
public class FileNameTests
{
    private const string Name = "vedtak\u202Efdp.exe";

    [Fact]
    public async Task Answer_KeepsTheCharactersThatTurnText()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"navn","type":"Input","dataModelBindings":{"simpleBinding":"navn"} }""")
            .Print(new Skjema { Navn = Name });

        Assert.Contains(Name, pdf, StringComparison.Ordinal);
    }
}
