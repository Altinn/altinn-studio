using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartScopeAuthorizationServiceInitActivity() =>
        LibraryActivitySource.StartActivity("authorization.initialize_scopes");

    internal Activity? StartScopeAuthorizationActivity()
    {
        var activity = LibraryActivitySource.StartActivity("authorization.authorize_scope");
        return activity;
    }
}
