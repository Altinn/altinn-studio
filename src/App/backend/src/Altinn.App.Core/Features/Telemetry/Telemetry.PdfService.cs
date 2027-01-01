using System.Diagnostics;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGeneratePdfActivity(Instance? instance, string? taskId)
    {
        var activity = LibraryActivitySource.StartActivity("pdf.generate");
        activity?.SetInstanceId(instance);
        activity?.SetTaskId(taskId);
        return activity;
    }

    /// <summary>The app's work on what a PDF without a browser says.</summary>
    internal Activity? StartBuildPdfDocumentActivity() => LibraryActivitySource.StartActivity("pdf.build_document");
}
