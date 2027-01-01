using System.Security.Claims;
using System.Text.Json;
using Altinn.App.Core.Features.ExternalApi;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What expressions in a PDF can look up.</summary>
public class LookupTests
{
    private const string Input = """
        {"id":"navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari" };

    private static string Text(string id, string expression) =>
        $$"""{"id":"{{id}}","type":"Paragraph","textResourceBindings":{"title":{{expression}}} }""";

    [Theory]
    [InlineData("""["formatDate","2026-09-18T11:00:00Z","dd.MM.yyyy HH:mm"]""", "18.09.2026 13:00")]
    [InlineData("""["formatDate","2026-12-25T23:30:00","dd.MM.yyyy HH:mm"]""", "25.12.2026 23:30")]
    [InlineData("""["compare","2026-12-25T23:30:00Z","isSameDay","2026-12-26T12:00:00Z"]""", "true")]
    [InlineData("""["compare","2026-12-25T12:00:00Z","isSameDay","2026-12-25T23:30:00Z"]""", "false")]
    public async Task Dates_AreInNorwegianTime_UnlessTheyHaveNoTimeZone(string expression, string expected)
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", Input)
            .WithPdfLayout(Text("a", $"""["concat",{expression}]"""));

        Assert.Equal(expected, (await app.Print(_data)).Trim());
    }

    [Fact]
    public async Task ExternalApi_IsAskedOnce_AndGivesNothingWhenItsAnswerLacksTheValue()
    {
        PrintTestApp app = new PrintTestApp()
            .WithPage("Side1", Input)
            .WithPdfLayout(
                Text("a", """["externalApi","rolle","navn"]""")
                    + ","
                    + Text("b", """["concat","Alder ",["externalApi","rolle","alder"]]""")
                    + ","
                    + Text("c", """["concat","Uten",["externalApi","rolle","adresse"],["externalApi","tom","navn"]]""")
            );
        Mock<IExternalApiService> externalApis = app.Mock<IExternalApiService>();
        externalApis
            .Setup(api =>
                api.GetExternalApiData("rolle", It.IsAny<InstanceIdentifier>(), It.IsAny<Dictionary<string, string>>())
            )
            .ReturnsAsync(new ExternalApiDataResult(new { Navn = "Ola", Alder = 0 }, true));
        externalApis
            .Setup(api =>
                api.GetExternalApiData("tom", It.IsAny<InstanceIdentifier>(), It.IsAny<Dictionary<string, string>>())
            )
            .ReturnsAsync(new ExternalApiDataResult(null, true));

        string pdf = await app.Print(_data);

        // Zero counts as nothing, as it does in the frontend
        Assert.Equal("Ola\nAlder \nUten\n", pdf.ReplaceLineEndings("\n"));
        externalApis.Verify(
            api =>
                api.GetExternalApiData("rolle", It.IsAny<InstanceIdentifier>(), It.IsAny<Dictionary<string, string>>()),
            Times.Once
        );
    }

    [Fact]
    public async Task AuthContext_KnowsTheProcessActionsOfTheTask()
    {
        PrintTestApp app = new PrintTestApp()
            .WithTask(
                PrintTestApp.TaskId,
                new AltinnTaskExtension { AltinnActions = [new("godkjenn"), new("sign", ActionType.ServerAction)] }
            )
            .WithPage("Side1", Input)
            .WithPdfLayout(
                Text("a", """["concat",["authContext","read"],["authContext","godkjenn"],["authContext","sign"]]""")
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
            .ReturnsAsync(
                (Instance _, ClaimsPrincipal _, List<AltinnAction> actions, CancellationToken _) =>
                    [
                        .. actions.Select(action => new UserAction
                        {
                            Id = action.Value,
                            ActionType = action.ActionType,
                            Authorized = action.Value != "write",
                        }),
                    ]
            );

        string pdf = await app.Print(_data);

        Assert.Equal("truetruefalse\n", pdf.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("Published", "Fil: 7c1f")]
    [InlineData("UploadProcessing", "Fil: ")]
    public async Task DisplayValueOfAFileTransfer_IsTheFileOnceItIsSent(string status, string expected)
    {
        const string transfer = """
            {"id":"fil","type":"BrokerFileTransfer","dataModelBindings":{"fileTransferId":"navn","fileTransferStatus":"tom"} }
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", $"{Input},{transfer}")
            .WithPdfLayout(Text("a", """["concat","Fil: ",["displayValue","fil"]]"""))
            .Print(new Skjema { Navn = "7c1f", Tom = status });

        Assert.Equal(expected + "\n", pdf.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("nb", null, "05.06.2026")]
    [InlineData("en", null, "06/05/2026")]
    [InlineData("en", "yyyy.MM.dd", "2026.06.05")]
    public async Task DisplayValueOfADate_IsWhatTheFormShows(string language, string? format, string expected)
    {
        string date = $$"""
            {"id":"dato","type":"Datepicker","format":{{JsonSerializer.Serialize(
                format
            )}},"dataModelBindings":{"simpleBinding":"navn"} }
            """;
        PdfDocument document = await new PrintTestApp()
            .WithPage("Side1", $"{Input},{date}")
            .WithPdfLayout(Text("a", """["displayValue","dato"]"""))
            .WithLanguages("nb", "en")
            .Build(new Skjema { Navn = "2026-06-05" }, language: language);

        Assert.Equal(expected, Assert.IsType<Text>(Assert.Single(document.Blocks)).Content);
    }

    [Fact]
    public async Task ComponentsWithEachOthersAnswersInTheirTitlesOrTheirOwnInTheDescription_ArePrinted()
    {
        const string a = """
            {"id":"a","type":"Input","textResourceBindings":{"title":["concat","A etter ",["displayValue","b"]]},"dataModelBindings":{"simpleBinding":"navn"}}
            """;
        const string b = """
            {"id":"b","type":"Input","textResourceBindings":{"title":["concat","B etter ",["displayValue","a"]],"description":["displayValue","b"]},"dataModelBindings":{"simpleBinding":"tom"}}
            """;
        PrintTestApp app = new PrintTestApp().WithPage("Side1", $"{a},{b}");

        string pdf = await app.Print(new Skjema { Navn = "Kari", Tom = "Ola" });

        AssertPrinted("Facts\nA etter Ola: Kari\nB etter Kari: Ola\n", pdf);
        Assert.Empty(app.ExpressionWarnings);
    }

    [Fact]
    public async Task AnswerThatAsksForItself_IsPrintedWithoutIt()
    {
        PrintTestApp app = new PrintTestApp().WithPage(
            "Side1",
            """{"id":"a","type":"Text","textResourceBindings":{"title":"A"},"value":["concat","her:",["displayValue","a"]]}"""
        );

        string pdf = await app.Print(_data);

        AssertPrinted("Facts\nA: her:\n", pdf);
        Assert.Single(app.ExpressionWarnings);
    }

    [Fact]
    public async Task RowsHiddenByAnAnswerInThem_AreNotPrinted()
    {
        const string people = """
            {"id":"personer","type":"RepeatingGroup","hiddenRow":["equals",["component","person-navn"],"Eva"],
             "dataModelBindings":{"group":"personer"},"children":["person-navn"],"maxCount":9},
            {"id":"person-navn","type":"Input","textResourceBindings":{"title":"Navn"},"dataModelBindings":{"simpleBinding":"personer.navn"}}
            """;
        string pdf = await new PrintTestApp()
            .WithPage("Side1", people)
            .Print(new Skjema { Personer = [new Person { Navn = "Ola" }, new Person { Navn = "Eva" }] });

        Assert.Contains("Ola", pdf, StringComparison.Ordinal);
        Assert.DoesNotContain("Eva", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstanceOwnerName_IsKnownInTextsAndExpressions()
    {
        string pdf = await new PrintTestApp()
            .WithPage("Side1", Input)
            .WithPdfLayout(Text("a", """["instanceContext","instanceOwnerName"]"""))
            .Print(_data);

        Assert.Equal("Kari Nordmann\n", pdf.ReplaceLineEndings("\n"));
    }
}
