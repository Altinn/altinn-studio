using System.Security.Claims;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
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

    private const string Subform = """
        {"id":"fangst","type":"Subform","layoutSet":"Fangst","textResourceBindings":{"title":"Fangst"},
         "tableColumns":[{"headerContent":"Art","cellContent":{"query":"fisk"}}]}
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
    [InlineData(Subform, "Fangst: (Du har ikke lagt inn informasjon her)", "[Fangst] table\n  = Art\n  | Torsk")]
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

    [Fact]
    public async Task RightToRead_IsAskedForOnce_WhenSeveralDataTypesTakeIt()
    {
        PrintTestApp app = AppWithSecrets($$"""{{Subform}},{"id":"v","type":"AttachmentList"}""");
        List<string> asked = [];
        SetUpPolicy(
            app,
            action =>
            {
                asked.Add(action.Value);
                return new UserAction { Id = action.Value, Authorized = true };
            }
        );
        List<ClaimsPrincipal> readers = [];
        SetUpAuthorizeAction(app)
            .ReturnsAsync(
                (
                    AppIdentifier _,
                    InstanceIdentifier _,
                    ClaimsPrincipal reader,
                    string _,
                    string? _,
                    CancellationToken _
                ) =>
                {
                    readers.Add(reader);
                    return true;
                }
            );

        await app.Print(_data);

        Assert.Equal([RequiredAction], asked);
        AssertIsReader("service owner", Assert.Single(readers));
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

    /// <summary>Policies have rules for the organisation or the user, and a lowest level of authentication.</summary>
    private static void AssertIsReader(string expected, ClaimsPrincipal? reader)
    {
        string? org = reader?.FindFirst(AltinnUrns.Org)?.Value;
        string? userId = reader?.FindFirst(AltinnUrns.UserId)?.Value;
        Assert.Equal(
            expected == "user" ? (null, $"{TestAuthentication.DefaultUserId}") : (TestAuthentication.DefaultOrg, null),
            (org, userId)
        );
        Assert.NotNull(reader?.FindFirst(AltinnUrns.AuthenticationLevel));
    }
}
