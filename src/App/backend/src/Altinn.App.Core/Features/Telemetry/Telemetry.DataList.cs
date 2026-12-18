using System.Diagnostics;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartDataListActivity() => LibraryActivitySource.StartActivity("data_list.get");

    internal Activity? StartDataListActivity(InstanceIdentifier instanceIdentifier)
    {
        var activity = LibraryActivitySource.StartActivity("data_list.get_for_instance");
        activity?.SetInstanceId(instanceIdentifier.InstanceGuid);
        return activity;
    }
}
