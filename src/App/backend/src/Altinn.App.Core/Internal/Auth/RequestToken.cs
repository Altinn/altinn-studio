using Microsoft.AspNetCore.Http;

namespace Altinn.App.Core.Internal.Auth;

/// <summary>
/// Reads the token a request carries.
/// </summary>
internal static class RequestToken
{
    private const string BearerPrefix = "Bearer ";

    /// <summary>
    /// The token in the cookie, or else the bearer token of the <c>Authorization</c> header, or an empty string when
    /// the request carries neither. The cookie comes first, since the app frontend sends it with every request.
    /// </summary>
    public static string Read(HttpContext context, string cookieName)
    {
        string? token = context.Request.Cookies[cookieName];
        if (!string.IsNullOrEmpty(token))
            return token;

        return Bearer(context.Request.Headers.Authorization.ToString()) ?? string.Empty;
    }

    /// <summary>The token of a bearer <c>Authorization</c> header, or <c>null</c> for another scheme.</summary>
    public static string? Bearer(string? authorization) =>
        authorization is not null && authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)
            ? authorization[BearerPrefix.Length..].Trim()
            : null;
}
