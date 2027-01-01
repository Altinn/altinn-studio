using System.Net;
using System.Security.Claims;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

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

    private const string People = """
        {"id":"personer","type":"RepeatingGroup","textResourceBindings":{"title":"Personer"},
         "dataModelBindings":{"group":"personer"},"children":["person-navn"],"maxCount":9},
        {"id":"person-navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"personer.navn"}}
        """;

    private static Skjema Data => new() { Navn = "Kari", Personer = [new Person { Navn = "Ola" }] };

    private static string Summary(string id) =>
        $$"""{"id":"s-{{id}}","type":"Summary2","target":{"type":"component","id":"{{id}}"} }""";

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, "The PDF service answered 422: too deep")]
    [InlineData(HttpStatusCode.FailedDependency, "The PDF service answered 424: too deep")]
    [InlineData(HttpStatusCode.InternalServerError, "The PDF service answered 500")]
    public async Task ServiceThatCannotPrint_IsQuotedOnlyWhenItsReasonHasNoAnswers(
        HttpStatusCode status,
        string expected
    )
    {
        const string answer = """{"title":"Kan ikke skrives ut","detail":"too deep"}""";
        PrintTestApp app = new PrintTestApp().WithPage("Side1", NameInput);

        var exception = await Assert.ThrowsAsync<PdfGenerationException>(() => app.MakePdf(Data, status, answer));

        Assert.Equal(expected, exception.Message);
        Assert.Equal(answer, exception.Data["responseContent"]);
    }

    [Theory]
    [InlineData("optionLabel", "\"valg\"")]
    [InlineData("displayValue", "")]
    [InlineData("authContext", "")]
    public async Task LookupWithAnAnswerAsItsName_KeepsItOutOfTheLog(string function, string second)
    {
        string arguments = "[\"dataModel\",\"navn\"]" + (second == "" ? "" : "," + second);
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                $$"""{"id":"oppslag","type":"Paragraph","textResourceBindings":{"title":["{{function}}",{{arguments}}]} }"""
            );
        app.Mock<IAuthorizationService>()
            .Setup(authorization =>
                authorization.AuthorizeActions(
                    It.IsAny<Instance>(),
                    It.IsAny<ClaimsPrincipal>(),
                    It.IsAny<List<AltinnAction>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([]);

        await app.Print(Data);

        Assert.DoesNotContain("Kari", Assert.Single(app.ExpressionExceptions), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""["not",["dataModel","navn"]]""")]
    [InlineData("""["equals",["component",null],false]""")]
    [InlineData("""["equals",["component","personer"],null]""")]
    [InlineData("""["equals",["component","finnes-ikke"],null]""")]
    public async Task ConditionThatCannotBeEvaluated_HidesNothing(string condition)
    {
        string shown = NameInput.Replace("\"type\"", $"\"hidden\":{condition},\"type\"", StringComparison.Ordinal);

        string pdf = await new PrintTestApp()
            .WithPage("Side1", People)
            .WithPage("Side2", shown, hidden: condition)
            .WithSettings(settings => settings.Pages!.ExcludeFromPdf = ["Side1"])
            .Print(Data);

        AssertPrinted("Facts\nNavn: Kari\n", pdf);
    }

    [Theory]
    [InlineData("[\"component\",null]", "true")]
    [InlineData("true", "[\"component\",null]")]
    public async Task ConditionThatCannotBeEvaluated_LeavesTheOtherOnesAroundAndInsideIt(string outer, string inner)
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""
                {"id":"gruppe","type":"Group","children":["skjult"],"hidden":{{outer}} },
                {"id":"skjult","type":"Paragraph","textResourceBindings":{"title":"Skjult"},"hidden":{{inner}} }
                """
            )
            .WithPdfLayout(Summary("skjult"))
            .Print(Data);

        Assert.Equal("", pdf);
    }

    [Fact]
    public async Task ExpressionThatAsksForDataInAnAttachment_HasNoValue_AndTheRestIsPrinted()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage(
                "Side1",
                NameInput.Replace(
                    "\"type\"",
                    "\"hidden\":[\"equals\",[\"dataModel\",\"navn\",\"vedlegg\"],\"Kari\"],\"type\"",
                    StringComparison.Ordinal
                )
            )
            .WithUpload("vedlegg", "a.pdf");

        AssertPrinted("Facts\nNavn: Kari\n", await app.Print(Data));
        Assert.Single(app.ExpressionWarnings);
    }

    [Fact]
    public async Task ValueThatCannotBeEvaluated_IsNoValue()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", NameInput)
            .WithPdfLayout(
                """{"id":"ukjent","type":"Text","textResourceBindings":{"title":"Sum"},"value":["formatNumber",1]}"""
            )
            .Print(Data);

        AssertPrinted("Sum | ", pdf);
    }

    [Fact]
    public async Task PageOutsideThePageOrder_CanBeSummarisedAndLookedUp()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph","textResourceBindings":{"title":"Tekst"}}""")
            .WithPage("BareForPdf", NameInput)
            .WithPdfLayout($$"""{{Summary("navn")}},{"id":"svar","type":"Text","value":["component","navn"]}""")
            .WithSettings(settings => settings.Pages!.Order = ["Side1"])
            .Print(Data);

        AssertPrinted("Navn: Kari\n | Kari\n", pdf);
    }

    [Fact]
    public async Task ExpressionInThePdfLayout_CanAskForAnAnswerThere()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"tekst","type":"Paragraph","textResourceBindings":{"title":"Tekst"}}""")
            .WithPdfLayout($$"""{{NameInput}},{"id":"svar","type":"Text","value":["component","navn"]}""")
            .Print(Data);

        AssertPrinted("Navn: Kari\n | Kari\n", pdf);
    }

    /// <summary>The app's own code for options, which gets the same parameters as from the app.</summary>
    [Fact]
    public async Task Options_AreAskedForWithTheLanguageAndEveryParameter()
    {
        Dictionary<string, string>? asked = null;
        PrintTestApp app = new PrintTestApp().WithPage(
            "Side1",
            """
            {"id":"valg","type":"Dropdown","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"navn"},"optionsId":"skoler",
             "queryParameters":{"kommune":["dataModel","tom"],"navn":["dataModel","navn"],"feil":["finnes ikke"]}}
            """
        );
        app.Mock<IAppOptionsService>()
            .Setup(options => options.GetOptions("skoler", It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
            .Callback((string _, string? _, Dictionary<string, string> parameters) => asked = parameters)
            .ReturnsAsync(new AppOptions { Options = [new AppOption { Value = "Kari", Label = "Karis skole" }] });

        string pdf = await app.Print(Data);

        AssertPrinted("Facts\nValg: Karis skole\n", pdf);
        Assert.Equal(
            [("language", "nb"), ("kommune", null), ("navn", "Kari"), ("feil", null)],
            asked!.Select(parameter => (parameter.Key, (string?)parameter.Value))
        );
    }

    [Fact]
    public async Task OptionsWhoseCodeFails_LeaveTheValue()
    {
        PrintTestApp app = WithFailingOptions(new KeyNotFoundException());

        AssertPrinted("Facts\nValg: Kari\n", await app.Print(Data));
        Assert.Single(app.Warnings, warning => warning!.Contains("skoler", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListWithoutOptions_LeavesTheValues_AndIsLoggedOnceForEachComponent(bool isMissing)
    {
        PrintTestApp app = new PrintTestApp().WithPage(
            "Side1",
            """
            {"id":"personer","type":"RepeatingGroup","textResourceBindings":{"title":"Personer"},"dataModelBindings":{"group":"personer"},"children":["valg","annet"]},
            {"id":"valg","type":"Checkboxes","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"personer.navn"},"optionsId":"skoler",
             "queryParameters":{"navn":["dataModel","personer.navn"]}},
            {"id":"annet","type":"MultipleSelect","textResourceBindings":{"title":"Annet"},"dataModelBindings":{"simpleBinding":"personer.navn"},"optionsId":"skoler"}
            """
        );
        app.Mock<IAppOptionsService>()
            .Setup(options => options.GetOptions("skoler", It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new AppOptions { Options = isMissing ? null : [] });

        string pdf = await app.Print(
            new Skjema { Personer = [new Person { Navn = "a,b" }, new Person { Navn = "c" }] }
        );

        AssertPrinted("Facts\n[Personer] rows\n  Valg: a, b\n  Annet: a, b\n  --\n  Valg: c\n  Annet: c\n", pdf);
        Assert.Equal(
            [
                "The PDF found no options in skoler for component valg",
                "The PDF found no options in skoler for component annet",
            ],
            app.Warnings.Where(warning => warning!.Contains("skoler", StringComparison.Ordinal))
        );
    }

    /// <summary>The PDF is made again later, and then has the texts.</summary>
    [Theory]
    [InlineData(Dropdown)]
    [InlineData("""{"id":"tekst","type":"Text","value":["optionLabel","skoler","1"]}""")]
    public async Task OptionsFromAServiceThatFails_StopThePdf(string component)
    {
        PrintTestApp app = WithFailingOptions(new HttpRequestException(), component);

        await Assert.ThrowsAsync<HttpRequestException>(() => app.Print(Data));
    }

    private const string Dropdown = """
        {"id":"valg","type":"Dropdown","textResourceBindings":{"title":"Valg"},"dataModelBindings":{"simpleBinding":"navn"},"optionsId":"skoler"}
        """;

    private static PrintTestApp WithFailingOptions(Exception exception, string component = Dropdown)
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", component);
        app.Mock<IAppOptionsService>()
            .Setup(options => options.GetOptions("skoler", It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
            .ThrowsAsync(exception);
        return app;
    }

    [Fact]
    public async Task ListThatTheAppDoesNotHave_IsEmpty()
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", List(secure: false));
        app.Mock<IDataListsService>()
            .Setup(lists => lists.GetDataList("biler", "nb", It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(new DataList { ListItems = null! });

        AssertPrinted("Facts\n[Biler] table\n  = Merke\n", await app.Print(Data));
    }

    [Fact]
    public async Task SecureList_IsTheOneForTheInstance()
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", List(secure: true));
        app.Mock<IDataListsService>()
            .Setup(lists =>
                lists.GetDataList(It.IsAny<InstanceIdentifier>(), "biler", "nb", It.IsAny<Dictionary<string, string>>())
            )
            .ReturnsAsync(new DataList { ListItems = [new { merke = "Volvo" }] });

        AssertPrinted("Facts\n[Biler] table\n  = Merke\n  | Volvo\n", await app.Print(Data));
    }

    private static string List(bool secure) =>
        $$"""
            {"id":"liste","type":"List","textResourceBindings":{"title":"Biler"},"dataListId":"biler","tableHeaders":{"merke":"Merke"},
             "secure":{{(secure ? "true" : "false")}} }
            """;

    [Theory]
    [InlineData("\"type\":\"Header\"", "There is no such type.")]
    [InlineData(
        "\"type\":\"Summary2\",\"target\":{\"type\":\"component\",\"id\":\"finnes-ikke\"}",
        "There is no component 'finnes-ikke' to summarize."
    )]
    [InlineData(
        "\"type\":\"Summary\",\"componentRef\":\"finnes-ikke\"",
        "There is no component 'finnes-ikke' to summarize."
    )]
    [InlineData("\"type\":\"Payment\"", "It belongs in a payment or signing task that the app has set up.")]
    [InlineData("\"type\":\"PaymentDetails\"", "It belongs in a payment or signing task that the app has set up.")]
    [InlineData("\"type\":\"SigneeList\"", "It belongs in a payment or signing task that the app has set up.")]
    [InlineData("\"type\":\"SigningDocumentList\"", "It belongs in a payment or signing task that the app has set up.")]
    public async Task ComponentThatTheAppHasToCorrect_StopsThePdfForGood_AndIsNamed(string component, string reason)
    {
        PrintTestApp app = new PrintTestApp()
            .WithTask(PrintTestApp.TaskId, new AltinnTaskExtension { TaskType = "pdf" })
            .WithPage("Side1", NameInput)
            .WithPdfLayout($$"""{"id":"feil",{{component}} }""");

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Print(Data));

        Assert.StartsWith("Component 'feil' of type ", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith(" cannot be printed. " + reason, failure.Message, StringComparison.Ordinal);
        Assert.True(failure.IsPermanent);
    }

    [Fact]
    public async Task AnswerOfAComponentThatTheAppHasToCorrect_IsNoValue()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", """{"id":"feil","type":"Header"}""")
            .WithPdfLayout(
                """{"id":"svar","type":"Text","textResourceBindings":{"title":"Svar"},"value":["displayValue","feil"]}"""
            )
            .Print(Data);

        AssertPrinted("Svar | ", pdf);
    }

    [Fact]
    public async Task FieldWithoutABinding_IsEmpty()
    {
        string pdf = await new PrintTestApp()
            .WithPage(
                "Side1",
                $$"""{"id":"felt","type":"Input","textResourceBindings":{"title":"Felt"} },{{NameInput}}"""
            )
            .Print(Data);

        AssertPrinted("Facts\nFelt: (Du har ikke lagt inn informasjon her)\nNavn: Kari\n", pdf);
    }

    private const string Broken = """
        {"id":"feil","type":"Input","dataModelBindings":{"simpleBinding":{"field":"navn","dataType":"finnes-ikke"} } }
        """;

    [Theory]
    [InlineData(Broken)]
    [InlineData("""{"id":"gruppe","type":"Group","children":["feil"]},""" + Broken)]
    public async Task ComponentThatCannotBePrinted_StopsThePdfUntilItCan_AndIsNamed(string components)
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", $"{components},{NameInput}");

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Print(Data));

        Assert.Equal("Component 'feil' of type Input could not be printed.", failure.Message);
        Assert.False(failure.IsPermanent);
    }

    [Fact]
    public async Task ComponentWhoseCodeFails_StopsThePdf_WithoutWhatTheCodeSaysInTheMessage()
    {
        var cause = new InvalidOperationException("No list for Kari");
        PrintTestApp app = new PrintTestApp().WithPage("Side1", List(secure: false));
        app.Mock<IDataListsService>()
            .Setup(lists => lists.GetDataList("biler", "nb", It.IsAny<Dictionary<string, string>>()))
            .ThrowsAsync(cause);

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Print(Data));

        Assert.DoesNotContain("Kari", failure.Message, StringComparison.Ordinal);
        Assert.Same(cause, failure.InnerException);
    }

    [Fact]
    public async Task ExpressionThatAsksForAComponentThatCannotBePrinted_HasNoValue()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", $$"""{"id":"gruppe","type":"Group","children":["feil"]},{{Broken}}""")
            .WithPdfLayout(
                """{"id":"svar","type":"Text","textResourceBindings":{"title":"Svar"},"value":["displayValue","gruppe"]}"""
            );

        AssertPrinted("Svar | ", await app.Print(Data));
        Assert.Single(app.ExpressionWarnings);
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
