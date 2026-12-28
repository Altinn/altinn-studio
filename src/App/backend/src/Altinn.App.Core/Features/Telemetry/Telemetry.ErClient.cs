using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetOrganizationActivity(string? orgNr)
    {
        var activity = LibraryActivitySource.StartActivity("register.get_organization");
        activity?.SetOrganizationNumber(orgNr);
        return activity;
    }
}
