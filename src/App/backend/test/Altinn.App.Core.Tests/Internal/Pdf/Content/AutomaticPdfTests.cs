using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a PDF contains when the task has no PDF layout.</summary>
public class AutomaticPdfTests
{
    private static readonly Skjema _data = new() { Navn = "Kari" };

    private static string Text(string id) =>
        $$"""{"id":"{{id}}","type":"Paragraph","textResourceBindings":{"title":"{{id}}"} }""";

    [Fact]
    public async Task PrintsThePagesInOrder_WithoutExcludedAndHiddenOnes()
    {
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", Text("en"))
            .WithPage("Side2", Text("to"))
            .WithPage("Side3", Text("tre"))
            .WithSettings(settings =>
            {
                settings.Pages!.Order = ["Side3", "Side2", "Side1"];
                settings.Pages.ExcludeFromPdf = ["Side2"];
            })
            .Build(_data);

        var task = Assert.IsType<Group>(document.Blocks[1]);
        Assert.Equal(["tre", "en"], task.Blocks.Cast<Text>().Select(text => text.Content));
    }

    [Fact]
    public async Task CoversTheChosenTasks_EachFromANewPage()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", Text("denne"))
            .WithPage("Side1", Text("første"), folder: "Task_A")
            .WithPage("Side1", Text("andre"), folder: "Task_B")
            .Print(_data, coveredTaskIds: ["Task_A", "Task_B", "Task_uten_sider"]);

        Assert.Equal("Facts\nførste\n[] <- new page\n  andre\n", pdf.ReplaceLineEndings("\n"));
    }
}
