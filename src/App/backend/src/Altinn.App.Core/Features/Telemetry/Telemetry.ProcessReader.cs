using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetStartEventsActivity() => LibraryActivitySource.StartActivity("process.get_start_events");

    internal Activity? StartGetStartEventIdsActivity() =>
        LibraryActivitySource.StartActivity("process.get_start_event_ids");

    internal Activity? StartIsStartEventActivity() => LibraryActivitySource.StartActivity("process.is_start_event");

    internal Activity? StartGetProcessTasksActivity() => LibraryActivitySource.StartActivity("process.get_tasks");

    internal Activity? StartGetProcessTaskIdsActivity() => LibraryActivitySource.StartActivity("process.get_task_ids");

    internal Activity? StartIsProcessTaskActivity() => LibraryActivitySource.StartActivity("process.is_task");

    internal Activity? StartGetExclusiveGatewaysActivity() =>
        LibraryActivitySource.StartActivity("process.get_exclusive_gateways");

    internal Activity? StartGetExclusiveGatewayIdsActivity() =>
        LibraryActivitySource.StartActivity("process.get_exclusive_gateway_ids");

    internal Activity? StartGetEndEventsActivity() => LibraryActivitySource.StartActivity("process.get_end_events");

    internal Activity? StartGetEndEventIdsActivity() =>
        LibraryActivitySource.StartActivity("process.get_end_event_ids");

    internal Activity? StartIsEndEventActivity() => LibraryActivitySource.StartActivity("process.is_end_event");

    internal Activity? StartGetSequenceFlowsActivity() =>
        LibraryActivitySource.StartActivity("process.get_sequence_flows");

    internal Activity? StartGetSequenceFlowIdsActivity() =>
        LibraryActivitySource.StartActivity("process.get_sequence_flow_ids");

    internal Activity? StartGetFlowElementActivity() => LibraryActivitySource.StartActivity("process.get_flow_element");

    internal Activity? StartGetNextElementsActivity() =>
        LibraryActivitySource.StartActivity("process.get_next_elements");

    internal Activity? StartGetOutgoingSequenceFlowsActivity() =>
        LibraryActivitySource.StartActivity("process.get_outgoing_sequence_flows");

    internal Activity? StartGetAllFlowElementsActivity() =>
        LibraryActivitySource.StartActivity("process.get_all_flow_elements");

    internal Activity? StartGetAltinnTaskExtensionActivity() =>
        LibraryActivitySource.StartActivity("process.get_altinn_task_extension");
}
