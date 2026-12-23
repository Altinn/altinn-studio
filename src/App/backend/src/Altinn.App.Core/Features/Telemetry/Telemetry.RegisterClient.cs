using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetPartyListForPartyIds(IReadOnlyList<int> partyIds)
    {
        var activity = LibraryActivitySource.StartActivity("register.get_parties_by_id");
        activity?.SetTag(InternalLabels.PartyIdCount, partyIds.Count);
        if (_registerEvents.IsEnabled(LogLevel.Information))
            LogEvent(
                _registerEvents,
                4,
                "altinn.register.parties",
                "Looking up parties",
                [
                    new(InternalLabels.PartyIdCount, partyIds.Count),
                    new("altinn.register.party_ids.values", partyIds.Count <= 10 ? partyIds.ToArray() : null),
                ]
            );
        return activity;
    }
}
