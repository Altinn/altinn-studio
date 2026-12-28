using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartSendSignatureReceiptActivity() =>
        LibraryActivitySource.StartActivity("signing.send_receipt");

    internal Activity? StartGetCorrespondenceHeadersActivity() =>
        LibraryActivitySource.StartActivity("signing.get_correspondence_headers");
}
