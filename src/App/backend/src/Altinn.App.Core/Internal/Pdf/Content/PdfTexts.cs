using Altinn.App.Core.Internal.Texts;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// The texts that PDFs have of their own. They are the frontend's texts with the same keys, so that an app that has
/// changed one of them changes it here too.
/// </summary>
internal static class PdfTexts
{
    // Before the texts, which add themselves to it
    private static readonly List<BackendTextResource> _all = [];

    public static IReadOnlyList<BackendTextResource> All => _all;

    public static readonly BackendTextResource DateSent = Add(
        "receipt.date_sent",
        "Dato sendt",
        "Dato sendt",
        "Date sent"
    );

    public static readonly BackendTextResource Sender = Add("receipt.sender", "Avsender", "Avsendar", "Sender");

    public static readonly BackendTextResource Receiver = Add("receipt.receiver", "Mottaker", "Mottakar", "Receiver");

    public static readonly BackendTextResource ReferenceNumber = Add(
        "receipt.ref_num",
        "Referansenummer",
        "Referansenummer",
        "Reference number"
    );

    private static BackendTextResource Add(
        string key,
        string nb,
        string nn,
        string en,
        params BackendTextVariable[] parameters
    )
    {
        var text = new BackendTextResource
        {
            Key = key,
            Texts = new LocalizedText(nb, nn, en),
            Variables = parameters,
        };
        _all.Add(text);
        return text;
    }
}
