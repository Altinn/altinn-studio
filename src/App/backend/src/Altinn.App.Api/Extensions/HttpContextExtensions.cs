using Altinn.App.Api.Controllers.Attributes;
using Altinn.App.Core.Infrastructure.Clients.Pdf;

namespace Altinn.App.Api.Extensions;

internal static class HttpContextExtensions
{
    internal static string? GetJsonSettingsName(this HttpContext context)
    {
        return context.GetEndpoint()?.Metadata.GetMetadata<JsonSettingsNameAttribute>()?.Name;
    }

    /// <summary>
    /// Whether the request comes from the PDF generator rendering a page of the app.
    /// </summary>
    internal static bool IsPdfRender(this HttpContext context)
    {
        return context.Request.Cookies.ContainsKey(PdfGeneratorClient.RenderCookieName);
    }
}
