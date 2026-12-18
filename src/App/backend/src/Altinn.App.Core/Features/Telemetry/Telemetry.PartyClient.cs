using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetPartyActivity(int? partyId)
    {
        var activity = LibraryActivitySource.StartActivity("register.get_party");
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }

    internal Activity? StartLookupPartyActivity() => LibraryActivitySource.StartActivity("register.lookup_party");
}
