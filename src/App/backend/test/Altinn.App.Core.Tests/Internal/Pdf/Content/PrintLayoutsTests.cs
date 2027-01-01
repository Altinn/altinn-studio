using System.Diagnostics;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;
using Altinn.App.Tests.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What the app keeps from one PDF to the next.</summary>
public class PrintLayoutsTests
{
    private const string NameInput = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari" };

    [Fact]
    public async Task LayoutsOfAFolder_AreReadOnce_ForSeveralPdfs()
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", NameInput);
        await using RunningApp running = app.Start();

        await running.Print(_data);
        await running.Print(_data);

        app.Mock<IAppResources>().Verify(resources => resources.GetLayoutsInFolder(TaskId), Times.Once);
    }

    [Fact]
    public void WhatIsWorkedOutFromTheLayouts_IsKept()
    {
        (FolderLayouts layouts, List<BaseComponent> components) = Read(NameInput);

        Assert.Same(layouts.GetDataTypes("skjema"), layouts.GetDataTypes("skjema"));
        Assert.Same(
            layouts.GetSettings<CommonSettings>(components[0]),
            layouts.GetSettings<CommonSettings>(components[0])
        );
    }

    [Fact]
    public void SettingsOfAnotherType_AreNotFound_AfterThoseOfAComponentWithTheSameId()
    {
        (FolderLayouts layouts, List<BaseComponent> components) = Read(
            """{"id":"tekst","type":"Heading"}""",
            """{"id":"tekst","type":"Paragraph"}"""
        );

        layouts.GetSettings<HeadingSettings>(components[0]);

        Assert.Throws<UnreachableException>(() => layouts.GetSettings<HeadingSettings>(components[1]));
    }

    [Fact]
    public async Task LayoutThatIsChangedWhileTheAppRuns_IsInTheNextPdf()
    {
        await using RunningApp running = new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(Text("Før"))
            .Start();
        AssertPrinted("Før", await running.Print(_data));

        running.ChangePdfLayout(Text("Etter"));

        AssertPrinted("Etter", await running.Print(_data));
    }

    [Fact]
    public async Task PdfsThatAreMadeAtTheSameTime_HaveTheirOwnAnswersAndLanguages()
    {
        PrintTestApp app = new PrintTestApp()
            .WithLanguages("nb", "en")
            .WithText("hilsen", "Hei")
            .WithText("hilsen", "Hello", language: "en")
            .WithPage(
                "Side1",
                """
                {"id":"personer","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":["person"]},
                {"id":"person","type":"Input","dataModelBindings":{"simpleBinding":"personer.navn"} }
                """
            )
            .WithPdfLayout(
                $$"""
                {{NameInput}},
                {"id":"hei","type":"Paragraph","textResourceBindings":{"title":"hilsen"} },
                {"id":"rader","type":"RepeatingGroup","textResourceBindings":{"title":"Rader"},
                 "dataModelBindings":{"group":"personer"},"children":["rad"]},
                {"id":"rad","type":"Input","textResourceBindings":{"title":"Rad"},"dataModelBindings":{"simpleBinding":"personer.navn"} }
                """
            );
        await using RunningApp running = app.Start();

        await Task.WhenAll(
            Enumerable
                .Range(1, 40)
                .Select(number =>
                    Task.Run(async () =>
                    {
                        bool isEnglish = number % 2 == 0;
                        List<Person> people =
                        [
                            .. Enumerable
                                .Range(0, 1 + number % 3)
                                .Select(row => new Person { Navn = $"{number}-{row}" }),
                        ];

                        string pdf = await running.Print(
                            new Skjema { Navn = $"Kari {number}", Personer = people },
                            isEnglish ? "en" : "nb"
                        );

                        AssertPrinted(
                            $"Navn: Kari {number}\n{(isEnglish ? "Hello" : "Hei")}\n[Rader] table\n  = Rad\n"
                                + string.Concat(people.Select(person => $"  | {person.Navn}\n")),
                            pdf
                        );
                    })
                )
        );
    }

    [Fact]
    public async Task DataTypesWithoutAModel_AreLeftOutOfThePdf_ButNotOfWhatIsKept()
    {
        PrintTestApp app = new PrintTestApp()
            .WithUpload("vedlegg", "a.pdf")
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph","hidden":["dataModel","navn","vedlegg"]}""");
        await using RunningApp running = app.Start();

        await running.Print(_data);

        Assert.Equal(["skjema", "vedlegg"], running.GetLayouts().GetDataTypes("skjema").Order());
    }

    [Theory]
    [InlineData(
        """{"id":"feil","type":"Paragraph","grid":true}""",
        "Component 'feil' has a setting that the PDF cannot read: $.grid: "
    )]
    [InlineData("""{"id":"feil"}""", "Component must have a string 'type' property. Was Undefined")]
    public async Task MistakeInALayout_StopsEveryPdf_WithTheSameError(string component, string expected)
    {
        await using RunningApp running = new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(component)
            .Start();

        Exception? first = await Record.ExceptionAsync(() => running.Print(_data));
        Exception? second = await Record.ExceptionAsync(() => running.Print(_data));

        Assert.Contains(expected, first?.ToString(), StringComparison.Ordinal);
        Assert.Contains(expected, second?.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_KeepsTheLayoutsBetweenRequests()
    {
        await using WebApplication app = AppBuilder.Build();
        await using AsyncServiceScope first = app.Services.CreateAsyncScope();
        await using AsyncServiceScope second = app.Services.CreateAsyncScope();

        Assert.Same(
            first.ServiceProvider.GetRequiredService<PrintLayouts>(),
            second.ServiceProvider.GetRequiredService<PrintLayouts>()
        );
    }

    /// <summary>A folder with each component on a page of its own.</summary>
    private static (FolderLayouts Layouts, List<BaseComponent> Components) Read(params string[] components)
    {
        var layouts = new FolderLayouts(
            $"{{{string.Join(',', components.Select((component, page) => $$"""
                "{{page}}":{"data":{"layout":[{{component}}]} }
                """))}}}"
        );
        return (
            layouts,
            [.. layouts.Pages.SelectMany(page => PageComponent.Parse(page.Value, page.Name, TaskId).ChildComponents)]
        );
    }

    private static string Text(string text) =>
        $$"""{"id":"tekst","type":"Paragraph","textResourceBindings":{"title":"{{text}}"} }""";
}
