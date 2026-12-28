using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartPrefillDataModelActivity() =>
        LibraryActivitySource.StartActivity("prefill.apply_external_data");

    internal Activity? StartPrefillDataModelActivity(string? partyId)
    {
        var activity = LibraryActivitySource.StartActivity("prefill.prefill_model");
        activity?.SetInstanceOwnerPartyId(partyId);
        return activity;
    }
}
