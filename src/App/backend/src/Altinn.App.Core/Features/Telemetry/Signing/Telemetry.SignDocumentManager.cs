using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetSignDocumentsActivity() => LibraryActivitySource.StartActivity("signing.get_documents");

    internal Activity? StartSynchronizeSigneeContextsWithSignDocumentsActivity(string taskId)
    {
        Activity? activity = LibraryActivitySource.StartActivity("signing.sync_signee_contexts_with_documents");
        activity?.SetTag(Labels.TaskId, taskId);
        return activity;
    }

    internal Activity? StartDownloadSignDocumentActivity() =>
        LibraryActivitySource.StartActivity("signing.download_document");
}
