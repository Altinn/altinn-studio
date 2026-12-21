using System.Diagnostics;
using static Altinn.App.Core.Features.Telemetry.Correspondence;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    private void InitCorrespondence(InitContext context) =>
        InitMetricCounter(context, MetricNameOrder, "{correspondence}", "Correspondences the app sent.");

    internal Activity? StartSendCorrespondenceActivity()
    {
        return LibraryActivitySource.StartActivity("correspondence.send");
    }

    internal Activity? StartCorrespondenceStatusActivity(Guid correspondenceId)
    {
        var activity = LibraryActivitySource.StartActivity("correspondence.get_status");
        activity?.AddTag(Labels.CorrespondenceId, correspondenceId);
        return activity;
    }

    internal void RecordCorrespondenceOrder(CorrespondenceResult result) =>
        _counters[MetricNameOrder].Add(1, Outcome(failed: result == CorrespondenceResult.Error));

    internal static class Correspondence
    {
        internal static readonly string MetricNameOrder = Metrics.CreateLibName("correspondence.orders");

        internal enum CorrespondenceResult
        {
            Success,
            Error,
        }
    }
}
