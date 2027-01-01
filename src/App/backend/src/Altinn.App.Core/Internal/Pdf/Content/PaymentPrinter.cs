using System.Globalization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Services;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Texts;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Prints what is paid for, and who paid whom.</summary>
internal sealed class PaymentPrinter(
    Instance instance,
    PrintTexts texts,
    IPaymentService payments,
    IProcessReader process,
    AppImplementationFactory implementations
)
{
    /// <summary>What the app would ask for now, or null when it cannot calculate an order.</summary>
    public async Task<Table?> PrintOrder(string? title, string? description) =>
        implementations.Get<IOrderDetailsCalculator>() is { } calculator
            ? await PrintOrder(await calculator.CalculateOrderDetails(instance, texts.Language), title, description)
            : null;

    /// <summary>What is paid for in the task, or the receipt for it. It is null when it is not a payment task.</summary>
    public async Task<Block?> PrintPayment(string taskId, string? title, string? description, bool isReceipt)
    {
        if (await GetPayment(taskId) is not { } payment)
        {
            return null;
        }

        return isReceipt
            ? await PrintReceipt(payment, title, description)
            : await PrintOrder(payment.OrderDetails, title, description);
    }

    private async Task<Block> PrintReceipt(PaymentInformation payment, string? title, string? description)
    {
        PaymentReceiver receiver = payment.OrderDetails.Receiver;
        PaymentDetails? details = payment.PaymentDetails;
        List<Block> blocks =
        [
            await PrintFacts(
                (PdfTexts.PaymentId, details?.PaymentId),
                (PdfTexts.PaymentReference, InstanceFacts.GetReference(instance)),
                (PdfTexts.PaymentDate, FormatDate(details?.ChargedDate)),
                (
                    PdfTexts.PaymentTotalAmount,
                    Join(Format(payment.OrderDetails.TotalPriceIncVat), payment.OrderDetails.Currency)
                )
            ),
            await PrintParty(
                PdfTexts.PaymentReceiver,
                (PdfTexts.PaymentName, receiver.Name),
                (PdfTexts.PaymentPhone, Format(receiver.PhoneNumber)),
                (PdfTexts.PaymentAddress, Format(receiver.PostalAddress)),
                (PdfTexts.PaymentReceiverOrganizationNumber, receiver.OrganizationNumber),
                (PdfTexts.PaymentAccountNumber, receiver.BankAccountNumber),
                (PdfTexts.PaymentEmail, receiver.Email)
            ),
        ];
        if (details?.Payer is { } payer)
        {
            blocks.Add(await PrintPayer(payer, details.CardDetails));
        }

        blocks.Add(await PrintOrder(payment.OrderDetails, title, description));
        return new Group(blocks);
    }

    private async Task<PaymentInformation?> GetPayment(string taskId)
    {
        // No payment can be started without a calculator
        if (
            process.GetAltinnTaskExtension(taskId)?.PaymentConfiguration is not { } configuration
            || implementations.Get<IOrderDetailsCalculator>() is null
        )
        {
            return null;
        }

        ValidAltinnPaymentConfiguration validConfiguration = configuration.Validate();
        return await payments.CheckPaymentStatus(instance, validConfiguration, taskId, texts.Language);
    }

    private async Task<Block> PrintPayer(Payer payer, CardDetails? card)
    {
        PayerPrivatePerson? person = payer.PrivatePerson;
        PayerCompany? company = payer.Company;
        PayerPrivatePerson? contact = company?.ContactPerson;
        return await PrintParty(
            PdfTexts.PaymentPayer,
            (PdfTexts.PaymentName, Join(person?.FirstName, person?.LastName)),
            (PdfTexts.PaymentPhone, Format(person?.PhoneNumber)),
            (PdfTexts.PaymentEmail, person?.Email),
            (PdfTexts.PaymentCompanyName, company?.Name),
            (PdfTexts.PaymentPayerOrganizationNumber, company?.OrganizationNumber),
            (PdfTexts.PaymentContactPerson, Join(contact?.FirstName, contact?.LastName)),
            (PdfTexts.PaymentContactPhone, Format(contact?.PhoneNumber)),
            (PdfTexts.PaymentContactEmail, contact?.Email),
            (PdfTexts.PaymentAddress, Format(payer.ShippingAddress)),
            (PdfTexts.PaymentCardNumber, card?.MaskedPan),
            (
                PdfTexts.PaymentCardExpiry,
                card?.ExpiryDate is { Length: 4 } expiry ? $"{expiry[..2]}/{expiry[2..]}" : null
            )
        );
    }

    private async Task<Table> PrintOrder(OrderDetails order, string? title, string? description)
    {
        List<TableRow> rows =
        [
            new([
                await Text(PdfTexts.PaymentDescription),
                AtTheEnd(await Text(PdfTexts.PaymentQuantity)),
                AtTheEnd(await Text(PdfTexts.PaymentPrice)),
            ])
            {
                IsHeader = true,
            },
            .. order.OrderLines.Select(line => new TableRow([
                Cells.Value(line.Name),
                AtTheEnd(Cells.Value(line.Quantity.ToString(CultureInfo.InvariantCulture))),
                Amount(line.PriceExVat * line.Quantity),
            ])),
        ];
        if (order.TotalVat > 0)
        {
            rows.Add(new TableRow([await Total(PdfTexts.PaymentVat), Amount(order.TotalVat)]));
        }

        rows.Add(new TableRow([await Total(PdfTexts.PaymentTotal), Amount(order.TotalPriceIncVat)]));
        return new Table(TableKind.Standard, rows) { Title = title, Description = description };

        async Task<TableCell> Text(BackendTextResource text) => Cells.Text(await texts.Get(text));
        async Task<TableCell> Total(BackendTextResource text) =>
            Cells.Text($"**{await texts.Get(text)}**") with
            {
                ColumnSpan = 2,
            };
        TableCell Amount(decimal amount) => AtTheEnd(Cells.Value(Join(Format(amount), order.Currency)));
        static TableCell AtTheEnd(TableCell cell) => cell with { Align = Alignment.End };
    }

    /// <summary>Who pays or is paid, side by side with the other one.</summary>
    private async Task<Block> PrintParty(
        BackendTextResource title,
        params (BackendTextResource Label, string? Value)[] facts
    ) =>
        new Group([await PrintFacts(facts)])
        {
            Title = await texts.Get(title),
            Kind = GroupKind.AboutTheInstance,
            Width = 6,
        };

    private async Task<Block> PrintFacts(params (BackendTextResource Label, string? Value)[] facts)
    {
        List<Fact> known = [];
        foreach ((BackendTextResource label, string? value) in facts)
        {
            if (!string.IsNullOrEmpty(value))
            {
                known.Add(new Fact(await texts.Get(label), value));
            }
        }

        return new Facts(known) { HasStrongValues = true };
    }

    private static string? Format(PhoneNumber? phone) =>
        string.IsNullOrEmpty(phone?.Number) ? null : Join(phone.Prefix, phone.Number);

    private static string? Format(Address? address) =>
        address is null ? null : Join(address.AddressLine1, address.PostalCode, address.City, address.Country);

    private string Format(decimal amount) => DisplayFormats.Amount(amount, texts.Language);

    private string? FormatDate(string? date) =>
        date is null ? null : DisplayFormats.Date(date, format: null, texts.Language);

    private static string? Join(params string?[] parts)
    {
        string joined = string.Join(' ', parts.Where(part => !string.IsNullOrEmpty(part)));
        return joined.Length > 0 ? joined : null;
    }
}
