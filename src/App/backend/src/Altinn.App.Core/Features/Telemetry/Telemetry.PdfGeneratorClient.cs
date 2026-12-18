using System.Diagnostics;

namespace Altinn.App.Core.Features;

partial class Telemetry
{
    internal Activity? StartGeneratePdfClientActivity()
    {
        var activity = LibraryActivitySource.StartActivity("pdf.request_generation");
        return activity;
    }
}
