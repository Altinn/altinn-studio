using System.Diagnostics;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;
using Altinn.App.Tests.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public class PrintSettingsStartupCheckTests
{
    private const string Navn = "\"dataModelBindings\":{\"simpleBinding\":\"navn\"}";
    private const string Rows = "\"dataModelBindings\":{\"questions\":\"personer\",\"answer\":\"personer.navn\"}";

    /// <summary>A mistake in each of the settings that only some types have, where a PDF reads it.</summary>
    public static TheoryData<string, Type, string, string> Mistakes { get; } =
        new()
        {
            { "Address", typeof(AddressSettings), "\"simplified\":\"nei\"", "$.simplified" },
            { "AttachmentList", typeof(AttachmentListSettings), "\"links\":\"nei\"", "$.links" },
            { "Date", typeof(DateSettings), "\"format\":1", "$.format" },
            { "Datepicker", typeof(DateSettings), $"{Navn},\"format\":1", "$.format" },
            { "Grid", typeof(GridSettings), "\"rows\":[{\"cells\":[{\"width\":1}]}]", "$.rows[0].cells[0].width" },
            { "Accordion", typeof(GroupSettings), "\"children\":[],\"headingLevel\":\"to\"", "$.headingLevel" },
            { "Group", typeof(GroupSettings), "\"children\":[],\"headingLevel\":\"to\"", "$.headingLevel" },
            { "Heading", typeof(HeadingSettings), "\"size\":2", "$.size" },
            { "Image", typeof(ImageSettings), "\"image\":true", "$.image" },
            { "InstanceInformation", typeof(InstanceInformationSettings), "\"elements\":true", "$.elements" },
            { "Summary", typeof(LegacySummarySettings), "\"componentRef\":1", "$.componentRef" },
            {
                "Likert",
                typeof(LikertSettings),
                $"{Rows},\"filter\":[{{\"key\":\"start\",\"value\":\"to\"}}]",
                "$.filter[0].value"
            },
            { "List", typeof(ListSettings), "\"secure\":\"nei\"", "$.secure" },
            { "Map", typeof(MapSettings), "\"zoom\":\"nær\"", "$.zoom" },
            { "Alert", typeof(NoticeSettings), "\"severity\":1", "$.severity" },
            { "Panel", typeof(NoticeSettings), "\"variant\":1", "$.variant" },
            { "Input", typeof(NumberSettings), $"{Navn},\"formatting\":true", "$.formatting" },
            { "Number", typeof(NumberSettings), "\"value\":1,\"formatting\":true", "$.formatting" },
            { "Checkboxes", typeof(OptionsSettings), $"{Navn},\"sortOrder\":1", "$.sortOrder" },
            { "Dropdown", typeof(OptionsSettings), $"{Navn},\"sortOrder\":1", "$.sortOrder" },
            { "FileUpload", typeof(OptionsSettings), "\"sortOrder\":1", "$.sortOrder" },
            { "Likert", typeof(OptionsSettings), $"{Rows},\"sortOrder\":1", "$.sortOrder" },
            { "LikertItem", typeof(OptionsSettings), $"{Navn},\"sortOrder\":1", "$.sortOrder" },
            { "MultipleSelect", typeof(OptionsSettings), $"{Navn},\"sortOrder\":1", "$.sortOrder" },
            { "Option", typeof(OptionsSettings), "\"value\":1,\"sortOrder\":1", "$.sortOrder" },
            { "RadioButtons", typeof(OptionsSettings), $"{Navn},\"sortOrder\":1", "$.sortOrder" },
            { "Cards", typeof(PartsSettings), "\"cards\":[{\"children\":[],\"title\":1}]", "$.cards[0].title" },
            {
                "Tabs",
                typeof(PartsSettings),
                "\"tabs\":[{\"id\":\"a\",\"children\":[],\"title\":1}]",
                "$.tabs[0].title"
            },
            {
                "RepeatingGroup",
                typeof(RepeatingGroupSettings),
                "\"dataModelBindings\":{\"group\":\"personer\"},\"children\":[],\"edit\":true",
                "$.edit"
            },
            { "Subform", typeof(SubformSettings), "\"layoutSet\":\"Fangst\",\"tableColumns\":true", "$.tableColumns" },
            { "Summary2", typeof(SummarySettings), "\"hideEmptyFields\":\"nei\"", "$.hideEmptyFields" },
            { "Date", typeof(ValueSettings), "\"direction\":1", "$.direction" },
            { "Number", typeof(ValueSettings), "\"direction\":1", "$.direction" },
            { "Option", typeof(ValueSettings), "\"direction\":1", "$.direction" },
            { "Text", typeof(ValueSettings), "\"direction\":1", "$.direction" },
        };

    [Theory]
    [MemberData(nameof(Mistakes))]
    [InlineData("Paragraph", typeof(CommonSettings), "\"grid\":true", "$.grid")]
    [InlineData("Paragraph", typeof(CommonSettings), "\"grid\":{\"xs\":13}", "$.grid.xs")]
    [InlineData("Paragraph", typeof(CommonSettings), "\"grid\":{\"sm\":13}", "$.grid.sm")]
    [InlineData("Alert", typeof(CommonSettings), "\"grid\":{\"innerGrid\":{\"sm\":13}}", "$.grid.innerGrid.sm")]
    [InlineData("TextArea", typeof(CommonSettings), "\"minCount\":\"ett\"", "$.minCount")]
    public async Task SettingThatStopsThePdf_StopsTheStart(string type, Type settings, string json, string path)
    {
        string component = $$"""{"id":"feil","type":"{{type}}",{{json}} }""";
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""")
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph"}""", folder: PrintTestApp.SubformFolder)
            .WithUpload("feil", "a.pdf")
            .WithPdfLayout(component);

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() =>
            app.Build(new Skjema { Navn = "Kari", Personer = [new Person { Navn = "Ola" }] })
        );
        string? mistakes = await Start(("Task_1", $$"""{"Pdf":{"data":{"layout":[{{component}}]} } }"""));

        Assert.Contains($" {path}: ", failure.InnerException?.Message, StringComparison.Ordinal);
        Assert.StartsWith(
            $"ui/Task_1/layouts/Pdf.json, component 'feil' of type {type}: {path}: ",
            mistakes,
            StringComparison.Ordinal
        );
        Assert.Throws<JsonException>(() => ComponentSettings.Read(ReadJson(component), type, settings));
    }

    [Fact]
    public void EverySettingThatIsChecked_IsReadByThePdf() =>
        Assert.Equal(
            ComponentTypes
                .All.SelectMany(type => type.Settings, (type, settings) => $"{type.Name} {settings.Name}")
                .Order(),
            Mistakes.Select(row => $"{row[0]} {((Type)row[1]).Name}").Order()
        );

    [Fact]
    public void SettingThatIsNotChecked_CannotBeReadByThePdf() =>
        Assert.Throws<UnreachableException>(() =>
            ComponentSettings.Read(ReadJson("{}"), "Paragraph", typeof(HeadingSettings))
        );

    [Theory]
    [InlineData("0")]
    [InlineData("13")]
    [InlineData("-1")]
    [InlineData("6.5")]
    [InlineData("\"13\"")]
    [InlineData("\"bred\"")]
    [InlineData("\"\"")]
    [InlineData("true")]
    public async Task WidthThatALineDoesNotHave_StopsTheStart_AndTheDeveloperIsToldWhatItCanBe(string width)
    {
        string component = $$"""{"id":"feil","type":"Input","grid":{"sm":{{width}} } }""";

        string? mistakes = await Start(("Task_1", $$"""{"Side1":{"data":{"layout":[{{component}}]} } }"""));

        Assert.Equal(
            "ui/Task_1/layouts/Side1.json, component 'feil' of type Input: $.grid.sm: "
                + "The width is neither a whole number from 1 to 12 nor \"auto\".",
            mistakes
        );
    }

    /// <summary>The filter would otherwise stop at the first question, and leave out every answer.</summary>
    [Fact]
    public async Task LikertFilterWithoutItsValue_StopsTheStart()
    {
        const string likert = """{"id":"feil","type":"Likert","filter":[{"key":"stop"}]}""";

        string? mistakes = await Start(("Task_1", $$"""{"Side1":{"data":{"layout":[{{likert}}]} } }"""));

        Assert.Contains("'feil' of type Likert: $.filter[0]: ", mistakes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryComponentWithAMistake_IsNamed_InEveryFolder()
    {
        const string task = """
            {
              "Side1":{"data":{"layout":[
                {"id":"alt","type":"Summary2","overrides":[{"hidden":true},{"hidden":["not",true]}]},
                {"id":"feil","type":"RepeatingGroup","dataModelBindings":{"group":"personer"},"children":[],
                 "tableColumns":{"a.b":{"width":1} } }
              ]} },
              "Pdf":{"data":{"layout":[{"id":"gammel","type":"Summary","componentRef":1},{"id":"rett","type":"Input"}]} }
            }
            """;
        const string subform = """{"Side1":{"data":{"layout":[{"id":"skjult","type":"Input","grid":true}]} } }""";

        string? mistakes = await Start(("Task_1", task), ("Fangst", subform));

        Assert.Equal(
            """
            ui/Task_1/layouts/Side1.json, component 'alt' of type Summary2: $.overrides[1].hidden: The JSON value could not be converted to System.Nullable`1[System.Boolean].
            ui/Task_1/layouts/Side1.json, component 'feil' of type RepeatingGroup: $.tableColumns['a.b'].width: The JSON value could not be converted to System.String.
            ui/Task_1/layouts/Pdf.json, component 'gammel' of type Summary: $.componentRef: The JSON value could not be converted to System.String.
            ui/Fangst/layouts/Side1.json, component 'skjult' of type Input: $.grid: The JSON value could not be converted to Altinn.App.Core.Internal.Pdf.Content.GridWidths.
            """.ReplaceLineEndings("\n"),
            mistakes
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Browser")]
    public async Task AppThatPrintsWithTheBrowser_IsNotChecked(string? renderer) =>
        Assert.Null(await Start(renderer, ("Task_1", "{")));

    [Fact]
    public async Task App_HasTheCheck()
    {
        await using WebApplication app = AppBuilder.Build();

        Assert.Single(app.Services.GetServices<IHostedService>().OfType<PrintSettingsStartupCheck>());
    }

    private static JsonElement ReadJson(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static Task<string?> Start(params (string Name, string Layouts)[] folders) => Start("Typst", folders);

    /// <summary>What the check says is wrong, a line for each mistake, or null when the app starts.</summary>
    private static async Task<string?> Start(string? renderer, params (string Name, string Layouts)[] folders)
    {
        var resources = new Mock<IAppResources>();
        resources
            .Setup(app => app.GetUiConfiguration())
            .Returns(
                new UiConfiguration { Folders = folders.ToDictionary(folder => folder.Name, _ => new LayoutSettings()) }
            );
        foreach ((string name, string layouts) in folders)
        {
            resources.Setup(app => app.GetLayoutsInFolder(name)).Returns(layouts);
        }

        var check = new PrintSettingsStartupCheck(
            new ConfigurationBuilder().AddInMemoryCollection([new(TypstPdfService.RendererKey, renderer)]).Build(),
            resources.Object
        );
        Exception? exception = await Record.ExceptionAsync(() => check.StartAsync(CancellationToken.None));
        return exception is null
            ? null
            : string.Join(
                '\n',
                Assert
                    .IsType<ApplicationConfigException>(exception)
                    .Message.ReplaceLineEndings("\n")
                    .Split("\n")
                    .Skip(1)
                    .Select(line => line.Replace("  - ", "", StringComparison.Ordinal))
            );
    }
}
