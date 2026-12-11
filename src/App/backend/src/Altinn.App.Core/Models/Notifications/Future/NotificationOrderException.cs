using System.Net;
using Altinn.App.Core.Exceptions;
using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Models.Notifications.Future;

/// <summary>
/// Exception thrown when a notification order could not be created.
/// </summary>
public sealed class NotificationOrderException : AltinnException
{
    internal NotificationOrderException(
        string? message,
        HttpStatusCode? statusCode,
        string? reasonPhrase,
        string? content,
        Exception? innerException
    )
        : base($"{message}: StatusCode={(int?)statusCode} Reason={reasonPhrase} Body={Capped(content)}", innerException)
    { }

    // Notifications' problem details say why it refused the order. The cap keeps an unexpected body, such as a
    // gateway's error page, from flooding the log, as PlatformHttpResponse does.
    private static string? Capped(string? content) =>
        content?.Length > PlatformHttpResponse.MaxCapturedContentLength
            ? content[..PlatformHttpResponse.MaxCapturedContentLength] + "… [truncated]"
            : content;
}
