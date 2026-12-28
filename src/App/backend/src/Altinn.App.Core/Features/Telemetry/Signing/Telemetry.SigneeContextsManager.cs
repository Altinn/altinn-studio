using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGenerateSigneeContextsActivity() =>
        LibraryActivitySource.StartActivity("signing.generate_signee_contexts");

    internal Activity? StartReadSigneesContextsActivity() =>
        LibraryActivitySource.StartActivity("signing.get_signee_contexts");
}
