using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Services;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.Platform.Storage.Interface.Models;
using Moq;
using static Altinn.App.Core.Tests.Internal.Pdf.Content.PrintTestApp;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>What a PDF shows of payments and signatures.</summary>
public class PaymentAndSigningTests
{
    /// <summary>The space between thousands, which does not end a line.</summary>
    private const string Space = "\u00a0";

    private const string Payment = """
        {"id":"betaling","type":"Payment","textResourceBindings":{"title":"Betaling"}}
        """;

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
}
