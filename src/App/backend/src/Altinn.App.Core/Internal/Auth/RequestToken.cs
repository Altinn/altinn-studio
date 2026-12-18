using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Microsoft.AspNetCore.Http;

namespace Altinn.App.Core.Internal.Auth;

/// <summary>
/// Reads the token a request carries.
/// </summary>
internal static class RequestToken
{
    private const string BearerPrefix = "Bearer ";

    private static readonly object _validatedKey = new();

    /// <summary>
    /// Keeps the token the runtime authentication validated on the request, so that <see cref="Caller"/> gives the
    /// caller the principal is made from.
    /// </summary>
    public static void SetValidated(HttpContext context, string token) => context.Items[_validatedKey] = token;

    /// <summary>
    /// The token of the caller of the request: the one the runtime authentication validated, or an empty string when
    /// it validated none. A workflow callback, which has its own authentication, and localtest, whose older tokens the
    /// runtime authentication does not validate, read the request with <see cref="Read"/> instead.
    /// </summary>
    public static string Caller(HttpContext context, string cookieName, bool isLocaltest)
    {
        if (context.Items.TryGetValue(_validatedKey, out object? validated) && validated is string token)
            return token;

        bool isWorkflowCallback = string.Equals(
            context.User?.Identity?.AuthenticationType,
            WorkflowCallbackAuthentication.Scheme,
            StringComparison.Ordinal
        );
        return isWorkflowCallback || isLocaltest ? Read(context, cookieName) : string.Empty;
    }

    /// <summary>
    /// The token in the cookie, or else the bearer token of the <c>Authorization</c> header, or an empty string when
    /// the request carries neither.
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
