namespace Altinn.App.Api.Infrastructure.Authentication;

/// <summary>
/// The names of the scheme that authenticates the users and systems that call the app with a token from Altinn
/// Authentication (<see cref="RuntimeAuthenticationHandler"/>).
/// </summary>
internal static class RuntimeAuthenticationDefaults
{
    /// <summary>
    /// The scheme's name. Apps and tests name it in authorization metadata, so it keeps the name it had in
    /// <c>JWTCookieAuthentication</c>.
    /// </summary>
    public const string AuthenticationScheme = "JwtCookie";

    /// <summary>
    /// The cookie Altinn 2 sets with a token, which the handler reads when the request has no bearer token.
    /// </summary>
    public const string AltinnTokenCookie = ".ALTINNTOKEN";
}
