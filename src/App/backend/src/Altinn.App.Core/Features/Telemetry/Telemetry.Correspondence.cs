using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Altinn.App.Core.Features.Correspondence.Models;
using Microsoft.Extensions.Logging;
using NetEscapades.EnumGenerators;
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

    internal void SetCorrespondence(Activity? activity, SendCorrespondenceResponse? response)
    {
        if (response is null)
            return;

        var items = response.Correspondences ?? [];
        int attachments = response.AttachmentIds?.Count ?? 0;
        if (items.Count == 1)
            activity?.SetTag(Labels.CorrespondenceId, items[0].CorrespondenceId);

        activity?.SetTag(InternalLabels.CorrespondenceCount, items.Count);
        activity?.SetTag(InternalLabels.AttachmentCount, attachments);
        if (_correspondenceEvents.IsEnabled(LogLevel.Information))
            LogEvent(
                _correspondenceEvents,
                2,
                "altinn.correspondence.sent",
                "Sent correspondence",
                [
                    new(InternalLabels.CorrespondenceCount, items.Count),
                    new(InternalLabels.AttachmentCount, attachments),
                    new("altinn.correspondence.ids", items.Select(c => c.CorrespondenceId.ToString()).ToArray()),
                    new("altinn.correspondence.statuses", items.Select(c => c.Status.ToString()).ToArray()),
                ]
            );
    }

    internal void RecordCorrespondenceOrder(CorrespondenceResult result) =>
        _counters[MetricNameOrder].Add(1, Outcome(failed: result == CorrespondenceResult.Error));

    internal static class Correspondence
    {
        internal static readonly string MetricNameOrder = Metrics.CreateLibName("correspondence.orders");

        [EnumExtensions(MetadataSource = MetadataSource.DisplayAttribute)]
        internal enum CorrespondenceResult
        {
            [Display(Name = "success")]
            Success,

            [Display(Name = "error")]
            Error,
        }
    }
}
