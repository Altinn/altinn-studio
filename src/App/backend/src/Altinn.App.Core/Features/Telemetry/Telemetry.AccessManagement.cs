using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartAppInstanceDelegationActivity() =>
        LibraryActivitySource.StartActivity("access_management.delegate");

    internal Activity? StartAppInstanceRevokeActivity() =>
        LibraryActivitySource.StartActivity("access_management.revoke");
}
