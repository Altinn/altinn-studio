using System.Diagnostics;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartAddEventActivity(Instance instance)
    {
        var activity = LibraryActivitySource.StartActivity("events.add");
        activity?.SetInstanceId(instance);
        return activity;
    }
}
