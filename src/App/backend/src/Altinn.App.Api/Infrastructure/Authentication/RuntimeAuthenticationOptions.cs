using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Altinn.App.Api.Infrastructure.Authentication;

/// <summary>
/// The options of <see cref="RuntimeAuthenticationHandler"/>.
/// </summary>
internal sealed class RuntimeAuthenticationOptions : AuthenticationSchemeOptions
{
    /// <summary>The cookie with the token, after the bearer token and <see cref="RuntimeAuthenticationDefaults.AltinnTokenCookie"/>.</summary>
    public string CookieName { get; set; } = "";

    /// <summary>Reads the cookies, also one the browser got in chunks.</summary>
    public ICookieManager CookieManager { get; set; } = new ChunkingCookieManager();

    /// <summary>
    /// How a token is validated. The issuer and signing keys of the OpenID configuration are added to it.
    /// </summary>
    public TokenValidationParameters TokenValidationParameters { get; set; } = new();

    /// <summary>
    /// Gets the OpenID configuration of Altinn Authentication, with the keys tokens are signed with. Without it, no
    /// token is valid.
    /// </summary>
    public IConfigurationManager<OpenIdConnectConfiguration>? ConfigurationManager { get; set; }

    /// <summary>Whether a token signed with a key the configuration does not have makes it fetch the configuration again.</summary>
    public bool RefreshOnIssuerKeyNotFound { get; set; } = true;
}
