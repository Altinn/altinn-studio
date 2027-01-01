using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a PDF contains when the task has no PDF layout.</summary>
public class AutomaticPdfTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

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
    public async Task StartsWithTheFactsAboutTheInstance()
    {
        PdfDocument document = await new PrintTestApp().WithPage("Side1", NameInput).Build(_data);

        var facts = Assert.IsType<Facts>(document.Blocks[0]);
        Assert.Equal(["Dato sendt", "Avsender", "Referansenummer"], facts.Items.Select(fact => fact.Name));
        Assert.Equal("Kari Nordmann", facts.Items[1].Value);
    }

    [Fact]
    public async Task LeavesOutSummariesAndComponentsShownAsOne()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {{NameInput}},
                {"id":"s","type":"Summary2","target":{"type":"component","id":"navn"} },
                {"id":"igjen","type":"Input","textResourceBindings":{"title":"Igjen"},"dataModelBindings":{"simpleBinding":"navn"},"renderAsSummary":true}
                """
            )
            .Print(_data);

        Assert.Equal("Facts\nNavn: Kari\n", pdf.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task HasTheSummariesOfOtherTasks()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {{NameInput}},
                {"id":"s1","type":"Summary2","target":{"type":"page","id":"Side1","taskId":"Task_A"} },
                {"id":"s2","type":"Summary2","target":{"type":"page","id":"Side1","taskId":"Task_1"} },
                {"id":"s3","type":"Summary2","target":{"type":"page","id":"Side1","taskId":""} }
                """
            )
            .WithPage("Side1", Text("fra oppgave A"), folder: "Task_A")
            .Print(_data);

        PrintTestApp.AssertPrinted("Facts\nNavn: Kari\nfra oppgave A", pdf);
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

    [Theory]
    [InlineData("en", "Name", "Sender")]
    [InlineData("EN", "Name", "Sender")]
    [InlineData("en-GB", "Name", "Sender")]
    [InlineData("en_GB", "Name", "Sender")]
    [InlineData("nb-NO", "Navn", "Avsender")]
    [InlineData("nn", "Navn", "Avsender")]
    [InlineData("norsk", "Navn", "Avsender")]
    [InlineData("", "Navn", "Avsender")]
    public async Task EveryText_IsInTheSameLanguage_WhichTheAppHas(string requested, string ownText, string builtInText)
    {
        PdfDocument document = await new PrintTestApp()
            .WithLanguages("en", "nb")
            .WithPage("Side1", NameInput.Replace("Navn", "navn-tittel"))
            .WithText("navn-tittel", "Navn")
            .WithText("navn-tittel", "Name", language: "en")
            .Build(_data, language: requested);

        Assert.Equal(ownText == "Name" ? "en" : "nb", document.Language);
        Assert.Contains(Assert.IsType<Facts>(document.Blocks[0]).Items, fact => fact.Name == builtInText);
        var form = Assert.IsType<Group>(document.Blocks[1]);
        Assert.Equal(ownText, Assert.IsType<Field>(Assert.Single(form.Blocks)).Label);
    }

    [Theory]
    [InlineData("nn", "en", "nn", "ur")]
    [InlineData("en", "ar", "en", "ur")]
    [InlineData("ar", "ar", "ur")]
    [InlineData("nb")]
    public async Task LanguageThatTheAppDoesNotHave_IsReplacedByTheOneTheFrontendTakes(
        string expected,
        params string[] available
    )
    {
        PdfDocument document = await new PrintTestApp()
            .WithLanguages(available)
            .WithPage("Side1", NameInput)
            .Build(_data, language: "se");

        Assert.Equal(expected, document.Language);
    }

    [Fact]
    public async Task ValuesThatTheAppSetsWhenAFormIsOpened_ArePrinted()
    {
        PrintTestApp app = WithValuesSetWhenAFormIsOpened();

        PrintTestApp.AssertPrinted("Facts\nNavn: Kari Nordmann", await app.Print(_data));
    }

    [Fact]
    public async Task ValuesThatTheAppSetsWhenAFormIsOpened_AreInTheSummariesOfEveryTask()
    {
        PrintTestApp app = WithValuesSetWhenAFormIsOpened()
            .WithPage("Side1", NameInput, folder: "Task_0")
            .WithPdfLayout(
                """
                {"id":"s1","type":"Summary2","target":{"type":"page","id":"Side1"} },
                {"id":"s2","type":"Summary2","target":{"type":"page","id":"Side1","taskId":"Task_0"} }
                """
            );

        PrintTestApp.AssertPrinted("Navn: Kari Nordmann\nNavn: Kari Nordmann", await app.Print(_data));
    }

    private static PrintTestApp WithValuesSetWhenAFormIsOpened()
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", NameInput);
        app.Mock<IDataProcessor>()
            .Setup(processor =>
                processor.ProcessDataRead(It.IsAny<Instance>(), It.IsAny<Guid?>(), It.IsAny<object>(), "nb")
            )
            .Callback((Instance _, Guid? _, object data, string? _) => ((Skjema)data).Navn += " Nordmann")
            .Returns(Task.CompletedTask);

        return app;
    }
}
