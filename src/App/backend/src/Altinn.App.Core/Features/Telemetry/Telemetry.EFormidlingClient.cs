using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartEFormidlingCreateMessageActivity() =>
        LibraryActivitySource.StartActivity("eformidling.create_message");

    internal Activity? StartEFormidlingUploadAttachmentActivity() =>
        LibraryActivitySource.StartActivity("eformidling.upload_attachment");

    internal Activity? StartEFormidlingSendMessageActivity() =>
        LibraryActivitySource.StartActivity("eformidling.send_message");

    internal Activity? StartEFormidlingGetMessageStatusActivity() =>
        LibraryActivitySource.StartActivity("eformidling.get_message_status");
}
