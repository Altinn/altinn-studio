using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Services;
using Altinn.App.Core.Features.Signing.Models;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;
using Signee = Altinn.App.Core.Features.Signing.Models.Signee;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a PDF shows of payments and signatures.</summary>
public class PaymentAndSigningTests
{
    /// <summary>The space between thousands, which does not end a line.</summary>
    private const string Space = "\u00a0";

    private const string Payment = """
        {"id":"betaling","type":"Payment","textResourceBindings":{"title":"Betaling"}}
        """;

    private const string Signees = """
        {"id":"signatarer","type":"SigneeList","textResourceBindings":{"title":"Signatarer"}}
        """;

    private const string Documents = """
        {"id":"dokumenter","type":"SigningDocumentList","textResourceBindings":{"description":"Dette signeres"}}
        """;

    private static readonly AltinnTaskExtension _signingTask = new()
    {
        TaskType = "signing",
        SignatureConfiguration = new AltinnSignatureConfiguration
        {
            DataTypesToSign = ["ref-data-as-pdf", "vedlegg"],
            SignatureDataType = "signatur",
        },
    };

    private static string SummaryOf(string id) =>
        $$"""{"id":"s","type":"Summary2","target":{"type":"component","id":"{{id}}"} }""";

    [Fact]
    public async Task SummaryOfAPayment_IsAReceipt()
    {
        PdfDocument document = await AppWithPayment(SummaryOf("betaling")).Build(new Skjema());

        Assert.EndsWith(" - Betalingskvittering", document.Heading, StringComparison.Ordinal);
        Group receipt = Assert.IsType<Group>(Assert.Single(document.Blocks));
        string[] facts =
        [
            .. receipt
                .Blocks.SelectMany(block => block is Group party ? party.Blocks : [block])
                .OfType<Facts>()
                .SelectMany(block => block.Items)
                .Where(fact => fact.Name != "Altinn reference")
                .Select(fact => $"{fact.Name}: {fact.Value}"),
        ];
        Assert.Equal(
            [
                "Betalings-ID: 42",
                "Dato for kjøp: 24.12.2026",
                "Total beløp: 2\u00a0500,50 NOK",
                "Navn: Testetaten",
                "Navn: Sophie Salt",
                "Utløpsdato: 06/28",
            ],
            facts
        );
    }

    [Fact]
    public async Task ReceiptThatCannotBePrinted_StopsThePdf()
    {
        PrintTestApp app = AppWithPayment(SummaryOf("betaling"), hasReceiver: false);

        await Assert.ThrowsAsync<PdfGenerationException>(() => app.Build(new Skjema()));
    }

    [Fact]
    public async Task PayerAndReceiver_AreSideBySide()
    {
        PdfDocument document = await AppWithPayment(SummaryOf("betaling")).Build(new Skjema());

        Group receipt = Assert.IsType<Group>(Assert.Single(document.Blocks));
        Assert.Equal(
            [("Mottaker", 6, GroupKind.AboutTheInstance), ("Betaler", 6, GroupKind.AboutTheInstance)],
            receipt.Blocks.OfType<Group>().Select(party => (party.Title, party.Width, party.Kind))
        );
    }

    [Fact]
    public async Task FactsInAReceipt_StandOut_UnlikeThoseAboutTheForm()
    {
        PdfDocument receipt = await AppWithPayment(SummaryOf("betaling")).Build(new Skjema());
        PdfDocument form = await AppWithPayment("""{"id":"i","type":"InstanceInformation"}""").Build(new Skjema());

        Group payment = Assert.IsType<Group>(Assert.Single(receipt.Blocks));
        Assert.True(Assert.Single(payment.Blocks.OfType<Facts>()).HasStrongValues);
        var about = Assert.IsType<Group>(Assert.Single(form.Blocks));
        Assert.False(Assert.IsType<Facts>(Assert.Single(about.Blocks)).HasStrongValues);
    }

    [Fact]
    public async Task PaymentInTheLayout_IsOnlyWhatIsPaidFor()
    {
        string pdf = await AppWithPayment(Payment).Print(new Skjema());

        AssertPrinted(
            $"""
            [Betaling] table
              = Beskrivelse | Antall | Pris
              | Gebyr | 2 | 2{Space}000,40 NOK
              | **MVA** <2 columns> | 500,10 NOK
              | **Totalt** <2 columns> | 2{Space}500,50 NOK
            """,
            pdf
        );
    }

    [Fact]
    public async Task SigneesInTheLayout_AreEveryoneWithTheirStatus()
    {
        string pdf = await AppWithSignees(Signees).Print(new Skjema());

        AssertPrinted(
            """
            [Signatarer] table
              = Navn | På vegne av | Status
              | Kari Nordmann |  | Signert
              | Ola Nordmann | Firma AS | Signert
              |  | Etaten | Delegering mislyktes
              | Per Hansen |  | Varsling mislyktes
              | Pål Hansen |  | Venter på signering
            """,
            pdf
        );
    }

    [Fact]
    public async Task SummaryOfSignees_IsTheSignaturesThatAreGiven()
    {
        string pdf = await AppWithSignees(SummaryOf("signatarer")).Print(new Skjema());

        AssertPrinted(
            """
            [Signatarer] AboutTheInstance
              Kari Nordmann / Digitalt signert gjennom Altinn 24.12.2026 kl. 13:00
              Ola Nordmann, på vegne av Firma AS / Digitalt signert gjennom Altinn 24.12.2026 kl. 13:00
            """,
            pdf
        );
    }

    [Fact]
    public async Task SignaturesInEnglish_HaveNoNorwegianInTheTime()
    {
        PdfDocument document = await AppWithSignees(SummaryOf("signatarer"))
            .WithLanguages("en")
            .Build(new Skjema(), language: "en");

        var signatures = Assert.IsType<Group>(Assert.Single(document.Blocks));
        Assert.Equal(
            "Digitally signed through Altinn 24 Dec 2026 at 13:00",
            Assert.IsType<Signature>(signatures.Blocks[0]).Time
        );
    }

    [Fact]
    public async Task TitleAboveSignatures_LooksAsInTheApp()
    {
        PdfDocument document = await AppWithSignees(SummaryOf("signatarer")).Build(new Skjema());

        var signatures = Assert.IsType<Group>(Assert.Single(document.Blocks));
        Assert.Equal((3, GroupKind.AboutTheInstance), (signatures.TitleLevel, signatures.Kind));
    }

    [Theory]
    [InlineData(Signees)]
    [InlineData(Documents)]
    public async Task SigningTables_HaveTheirOwnLook(string pdfLayout)
    {
        PdfDocument document = await AppWithSignees(pdfLayout).Build(new Skjema());

        Assert.Equal(TableKind.Signing, Assert.IsType<Table>(Assert.Single(document.Blocks)).Kind);
    }

    [Theory]
    [InlineData(Documents, "[] table")]
    [InlineData(null, "[Signerte dokumenter] table")]
    public async Task DocumentsToSign_AreInTheOrderTheyAreSigned(string? pdfLayout, string title)
    {
        string pdf = await new PrintTestApp()
            .WithTask(PrintTestApp.TaskId, _signingTask)
            .WithPage("Side1", Documents)
            .WithPdfLayout(pdfLayout ?? SummaryOf("dokumenter"))
            .WithUpload("vedlegg", "kart.png", "type-kart")
            .WithUpload("annet", "ikke-signert.txt")
            .WithUpload("ref-data-as-pdf", "skjema.pdf")
            .WithText("type-kart", "Kart")
            .Print(new Skjema());

        AssertPrinted(
            title
                + """

                  = Navn | Vedleggstype | Størrelse
                  | skjema.pdf | Skjema | 2 KB
                  | kart.png | Kart | 2 KB
                """,
            pdf
        );
    }

    private static PrintTestApp AppWithPayment(string pdfLayout, bool hasReceiver = true)
    {
        PrintTestApp app = new PrintTestApp()
            .WithTask(
                PrintTestApp.TaskId,
                new AltinnTaskExtension
                {
                    TaskType = "payment",
                    PaymentConfiguration = new AltinnPaymentConfiguration
                    {
                        PaymentDataType = "betalingsdata",
                        PaymentReceiptPdfDataType = "kvittering",
                    },
                }
            )
            .WithPage("Side1", Payment)
            .WithPdfLayout(pdfLayout);
        app.Mock<IOrderDetailsCalculator>();
        app.Mock<IPaymentService>()
            .Setup(payments =>
                payments.CheckPaymentStatus(
                    It.IsAny<Instance>(),
                    It.IsAny<ValidAltinnPaymentConfiguration>(),
                    PrintTestApp.TaskId,
                    "nb",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PaymentInformation
                {
                    TaskId = PrintTestApp.TaskId,
                    Status = PaymentStatus.Paid,
                    OrderDetails = new OrderDetails
                    {
                        PaymentProcessorId = "test",
                        Currency = "NOK",
                        Receiver = hasReceiver ? new PaymentReceiver { Name = "Testetaten" } : null!,
                        OrderLines =
                        [
                            new PaymentOrderLine
                            {
                                Id = "1",
                                Name = "Gebyr",
                                PriceExVat = 1000.2m,
                                Quantity = 2,
                                VatPercent = 25,
                            },
                        ],
                    },
                    PaymentDetails = new PaymentDetails
                    {
                        PaymentId = "42",
                        ChargedDate = "2026-12-24",
                        CardDetails = new CardDetails { ExpiryDate = "0628" },
                        Payer = new Payer
                        {
                            PrivatePerson = new PayerPrivatePerson { FirstName = "Sophie", LastName = "Salt" },
                        },
                    },
                }
            );
        return app;
    }

    private static PrintTestApp AppWithSignees(string pdfLayout)
    {
        PrintTestApp app = new PrintTestApp()
            .WithTask(PrintTestApp.TaskId, _signingTask)
            .WithPage("Side1", Signees)
            .WithPdfLayout(pdfLayout);
        var signed = new SignDocument { SignedTime = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc) };
        var company = new Signee.OrganizationSignee
        {
            OrgName = "Firma AS",
            OrgNumber = "1",
            OrgParty = new Party(),
        };
        app.Mock<ISigningService>()
            .Setup(signing =>
                signing.GetSigneeContexts(
                    It.IsAny<IInstanceDataAccessor>(),
                    _signingTask.SignatureConfiguration!,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                Person("Kari Nordmann", new SigneeContextState { IsAccessDelegated = true }, signed),
                new SigneeContext
                {
                    TaskId = PrintTestApp.TaskId,
                    Signee = new Signee.PersonOnBehalfOfOrgSignee
                    {
                        FullName = "Ola Nordmann",
                        SocialSecurityNumber = "1",
                        Party = new Party(),
                        OnBehalfOfOrg = company,
                    },
                    SigneeState = new SigneeContextState { IsAccessDelegated = true },
                    SignDocument = signed,
                },
                new SigneeContext
                {
                    TaskId = PrintTestApp.TaskId,
                    Signee = new Signee.OrganizationSignee
                    {
                        OrgName = "Etaten",
                        OrgNumber = "2",
                        OrgParty = new Party(),
                    },
                    SigneeState = new SigneeContextState { IsAccessDelegated = false },
                },
                Person(
                    "Per Hansen",
                    new SigneeContextState { IsAccessDelegated = true, CallToSignFailedReason = "Ingen e-post" }
                ),
                Person("Pål Hansen", new SigneeContextState { IsAccessDelegated = true }),
            ]);
        return app;
    }

    private static SigneeContext Person(string name, SigneeContextState state, SignDocument? signature = null) =>
        new()
        {
            TaskId = PrintTestApp.TaskId,
            Signee = new Signee.PersonSignee
            {
                FullName = name,
                SocialSecurityNumber = "1",
                Party = new Party(),
            },
            SigneeState = state,
            SignDocument = signature,
        };
}
