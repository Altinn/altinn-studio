using System.Security.Claims;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.App.Tests.Common.Auth;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using Moq.Language.Flow;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>Whose rights decide what a PDF shows, and what is left out without them.</summary>
public class ReaderRightsTests
{
    private const string RequiredAction = "les-hemmelig";

    private const string Input = """
        {"id":"navn","type":"Input","dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari" };

    [Theory]
    [InlineData("""{"id":"v","type":"AttachmentList"}""", "", "hemmelig.png")]
    [InlineData(
        """{"id":"filer","type":"FileUpload","textResourceBindings":{"title":"Filer"}}""",
        "Filer: (Du har ikke lagt inn informasjon her)",
        "[Filer] table\n  = Navn | Filstørrelse\n  | hemmelig.png | 2,00 KB"
    )]
    [InlineData(
        """{"id":"filer","type":"ImageUpload","textResourceBindings":{"title":"Bilde"}}""",
        "Bilde: (Du har ikke lastet opp noe bilde)",
        "Bilde: image hemmelig.png of hemmelig.png"
    )]
    public async Task DataThatTheReaderMayNotRead_IsLeftOut_AlsoInTheWorkflowEnginesCallback(
        string pdfLayout,
        string withoutRight,
        string withRight
    )
    {
        AssertPrinted(withoutRight, await Print(isInPolicy: false, isAllowedByApp: true));
        AssertPrinted(withoutRight, await Print(isInPolicy: true, isAllowedByApp: false));
        AssertPrinted(withRight, await Print(isInPolicy: true, isAllowedByApp: true));

        async Task<string> Print(bool isInPolicy, bool isAllowedByApp)
        {
            PrintTestApp app = AppWithSecrets(pdfLayout);
            SetUpPolicy(app, action => new UserAction { Id = action.Value, Authorized = isInPolicy });
            SetUpAuthorizeAction(app).ReturnsAsync(isAllowedByApp);

            return await app.Print(_data);
        }
    }

    /// <summary>What <see cref="IAuthorizationService"/> does when Altinn Authorization does not answer.</summary>
    [Theory]
    [InlineData("""{"id":"v","type":"AttachmentList"}""")]
    public async Task AuthorizationThatDoesNotAnswer_StopsThePdf(string pdfLayout)
    {
        PrintTestApp app = AppWithSecrets(pdfLayout);
        var failure = new KeyNotFoundException();
        SetUpPolicy(app, _ => throw failure);
        SetUpAuthorizeAction(app).ReturnsAsync(false);

        var exception = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Print(_data));

        Assert.Same(failure, exception.InnerException);
    }

    /// <summary>An app with a file and a subform entry that take a right to read.</summary>
    private static PrintTestApp AppWithSecrets(string pdfLayout)
    {
        PrintTestApp app = AppWith(pdfLayout)
            .InWorkflowCallback()
            .WithPage(
                "Side1",
                """{"id":"fisk","type":"Input","dataModelBindings":{"simpleBinding":"fisk"}}""",
                SubformFolder
            )
            .WithEntries(new Underskjema { Fisk = "Torsk" })
            .WithUpload("filer", "hemmelig.png");
        foreach (string type in new[] { "filer", "underskjema" })
        {
            app.Metadata.DataTypes.Single(dataType => dataType.Id == type).ActionRequiredToRead = RequiredAction;
        }

        return app;
    }

    private static void SetUpPolicy(PrintTestApp app, Func<AltinnAction, UserAction> decide) =>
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
                    actions.ConvertAll(action => decide(action))
            );

    private static ISetup<IAuthorizationService, Task<bool>> SetUpAuthorizeAction(PrintTestApp app) =>
        app.Mock<IAuthorizationService>()
            .Setup(authorization =>
                authorization.AuthorizeAction(
                    It.IsAny<AppIdentifier>(),
                    It.IsAny<InstanceIdentifier>(),
                    It.IsAny<ClaimsPrincipal>(),
                    RequiredAction,
                    null,
                    It.IsAny<CancellationToken>()
                )
            );

    private static PrintTestApp AppWith(string pdfLayout) =>
        new PrintTestApp().WithPage("Side1", Input).WithPdfLayout(pdfLayout);
}
