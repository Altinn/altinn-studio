using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGetUserProfileActivity()
    {
        var activity = LibraryActivitySource.StartActivity("profile.lookup");
        return activity;
    }

    internal Activity? StartGetUserProfileActivity(int? userId)
    {
        var activity = LibraryActivitySource.StartActivity("profile.get_by_user_id");
        activity?.SetUserId(userId);
        return activity;
    }
}
