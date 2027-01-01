using Altinn.App.Core.Features.Maskinporten.Exceptions;
using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>What happens to the PDF when it cannot get something that it shows.</summary>
internal static class ServiceFailures
{
    /// <summary>
    /// Whether no PDF is made, since it would be stored without what a service has, or with something the reader may not
    /// see. Clients can wrap the failure of a service in exceptions of their own. Other exceptions are mistakes in the
    /// app, which expressions and lists of options do without.
    /// </summary>
    public static bool StopsPdf(Exception exception) =>
        GetCauses(exception)
            .Any(cause =>
                cause
                    is PdfGenerationException
                        or HttpRequestException
                        or PlatformHttpException
                        or MaskinportenException
                        or OperationCanceledException
                        or TimeoutException
                        or IOException
            );

    private static IEnumerable<Exception> GetCauses(Exception exception)
    {
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            yield return cause;
        }
    }
}
