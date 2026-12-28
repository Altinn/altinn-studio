using System.Diagnostics;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetOptionsActivity() => LibraryActivitySource.StartActivity("options.get");

    internal Activity? StartGetOptionsActivity(InstanceIdentifier instanceIdentifier)
    {
        var activity = LibraryActivitySource.StartActivity("options.get");
        activity?.SetInstanceId(instanceIdentifier.InstanceGuid);
        return activity;
    }
}
